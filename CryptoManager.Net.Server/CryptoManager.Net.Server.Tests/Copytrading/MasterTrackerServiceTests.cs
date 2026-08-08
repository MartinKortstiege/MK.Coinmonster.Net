using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Threading.Channels;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class MasterTrackerServiceTests
    {
        private static readonly DateTime _now = DateTime.UtcNow;

        private sealed class Fixture : IDisposable
        {
            public MasterTrackerService Service { get; }
            public FakeMasterEventSourceFactory SourceFactory { get; }
            public Channel<PublishItem<MasterEvent>> Channel { get; }
            public TestDbContextFactory DbContextFactory { get; }
            public IServiceHeartbeatTracker HeartbeatTracker { get; } = new ServiceHeartbeatTracker();
            private readonly ServiceProvider _provider;

            public Fixture()
            {
                var dbName = Guid.NewGuid().ToString();
                var services = new ServiceCollection();
                services.AddDbContext<TrackerContext>(o => o.UseInMemoryDatabase(dbName));
                services.AddScoped<ICopyJournal, CopyJournal>();
                _provider = services.BuildServiceProvider();

                DbContextFactory = new TestDbContextFactory(dbName);
                SourceFactory = new FakeMasterEventSourceFactory();
                Channel = System.Threading.Channels.Channel.CreateUnbounded<PublishItem<MasterEvent>>();
                var publishOutput = new ChannelMasterEventPublishOutput(Channel.Writer);
                var configuration = new ConfigurationBuilder().Build();

                Service = new MasterTrackerService(
                    NullLogger<MasterTrackerService>.Instance,
                    configuration,
                    DbContextFactory,
                    SourceFactory,
                    publishOutput,
                    _provider.GetRequiredService<IServiceScopeFactory>(),
                    HeartbeatTracker);
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public void Dispose() => _provider.Dispose();
        }

        private static async Task<CopyGroup> AddGroupAsync(TrackerContext db, CopyGroupStatus status = CopyGroupStatus.Active, TradingMode mode = TradingMode.Spot)
        {
            var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "key", Secret = "secret" };
            db.UserApiKeys.Add(master);
            await db.SaveChangesAsync();

            var group = new CopyGroup
            {
                UserId = 1,
                Name = "Group",
                MasterAccountId = master.Id,
                MasterTradingMode = mode,
                Status = status,
                CreatedAt = _now,
                UpdatedAt = _now
            };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();
            return group;
        }

        private static SharedSpotOrder FilledBuyOrder(string orderId, string symbol = "BTCUSDT")
            => new SharedSpotOrder(null, symbol, orderId, SharedOrderType.Market, SharedOrderSide.Buy, SharedOrderStatus.Filled, _now)
            {
                QuantityFilled = new SharedOrderQuantity(baseAssetQuantity: 1m),
                AveragePrice = 100m
            };

        [Test]
        public async Task ReconcileSessionsAsync_ActiveSpotGroup_StartsOneSessionAndPropagatesEvent()
        {
            using var fixture = new Fixture();
            using (var db = fixture.CreateDbContext())
                await AddGroupAsync(db);

            await fixture.Service.ReconcileSessionsAsync(CancellationToken.None);

            Assert.That(fixture.SourceFactory.CreatedSources, Has.Count.EqualTo(1));

            await fixture.SourceFactory.CreatedSources[0].EmitSpotOrdersAsync(FilledBuyOrder("order-1"));

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            Assert.That(published!.Data.Single().Type, Is.EqualTo(MasterEventType.EntryFilled));

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.CopyJournalEntries.CountAsync(), Is.EqualTo(1));
            Assert.That(await verifyDb.ProcessedMasterEvents.CountAsync(), Is.EqualTo(1));
        }

        [Test]
        public async Task ReconcileSessionsAsync_SameOrderEmittedTwice_SimulatedReconnectReplayProducesNoDuplicate()
        {
            using var fixture = new Fixture();
            using (var db = fixture.CreateDbContext())
                await AddGroupAsync(db);

            await fixture.Service.ReconcileSessionsAsync(CancellationToken.None);
            var source = fixture.SourceFactory.CreatedSources[0];

            await source.EmitSpotOrdersAsync(FilledBuyOrder("order-1"));
            source.EmitConnectedChange(false);
            source.EmitConnectedChange(true);
            // Simulated post-reconnect REST catch-up re-delivering the same already-processed order.
            await source.EmitSpotOrdersAsync(FilledBuyOrder("order-1"));

            var publishedCount = 0;
            while (fixture.Channel.Reader.TryRead(out _))
                publishedCount++;

            Assert.That(publishedCount, Is.EqualTo(1));

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.CopyJournalEntries.CountAsync(), Is.EqualTo(1));
            Assert.That(await verifyDb.ProcessedMasterEvents.CountAsync(), Is.EqualTo(1));
        }

        [Test]
        public async Task ReconcileSessionsAsync_GroupPausedBetweenPasses_StopsSessionAndIgnoresFurtherEmissions()
        {
            using var fixture = new Fixture();
            CopyGroup group;
            using (var db = fixture.CreateDbContext())
                group = await AddGroupAsync(db);

            await fixture.Service.ReconcileSessionsAsync(CancellationToken.None);
            var source = fixture.SourceFactory.CreatedSources[0];

            using (var db = fixture.CreateDbContext())
            {
                var tracked = await db.CopyGroups.SingleAsync(x => x.Id == group.Id);
                tracked.Status = CopyGroupStatus.Paused;
                await db.SaveChangesAsync();
            }

            await fixture.Service.ReconcileSessionsAsync(CancellationToken.None);

            Assert.That(source.StopCallCount, Is.EqualTo(1));

            await source.EmitSpotOrdersAsync(FilledBuyOrder("order-2"));
            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ReconcileSessionsAsync_GroupDeletedBetweenPasses_StopsSession()
        {
            using var fixture = new Fixture();
            CopyGroup group;
            using (var db = fixture.CreateDbContext())
                group = await AddGroupAsync(db);

            await fixture.Service.ReconcileSessionsAsync(CancellationToken.None);
            var source = fixture.SourceFactory.CreatedSources[0];

            using (var db = fixture.CreateDbContext())
            {
                db.CopyGroups.Remove(await db.CopyGroups.SingleAsync(x => x.Id == group.Id));
                await db.SaveChangesAsync();
            }

            await fixture.Service.ReconcileSessionsAsync(CancellationToken.None);

            Assert.That(source.StopCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task ReconcileSessionsAsync_TwoConcurrentGroups_IndependentDedupNamespaces()
        {
            using var fixture = new Fixture();
            using (var db = fixture.CreateDbContext())
            {
                await AddGroupAsync(db);
                await AddGroupAsync(db);
            }

            await fixture.Service.ReconcileSessionsAsync(CancellationToken.None);
            Assert.That(fixture.SourceFactory.CreatedSources, Has.Count.EqualTo(2));

            // Same OrderId in both groups' independent order streams should both produce events.
            await fixture.SourceFactory.CreatedSources[0].EmitSpotOrdersAsync(FilledBuyOrder("shared-order-id"));
            await fixture.SourceFactory.CreatedSources[1].EmitSpotOrdersAsync(FilledBuyOrder("shared-order-id"));

            var publishedCount = 0;
            while (fixture.Channel.Reader.TryRead(out _))
                publishedCount++;

            Assert.That(publishedCount, Is.EqualTo(2));
        }

        [Test]
        public async Task ReconcileSessionsAsync_NewGroupAddedLater_PickedUpOnNextPass()
        {
            using var fixture = new Fixture();

            await fixture.Service.ReconcileSessionsAsync(CancellationToken.None);
            Assert.That(fixture.SourceFactory.CreatedSources, Is.Empty);

            using (var db = fixture.CreateDbContext())
                await AddGroupAsync(db);

            await fixture.Service.ReconcileSessionsAsync(CancellationToken.None);
            Assert.That(fixture.SourceFactory.CreatedSources, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task SessionConnectedChangeToTrue_RequestsReconciliation()
        {
            var dbName = Guid.NewGuid().ToString();
            var services = new ServiceCollection();
            services.AddDbContext<TrackerContext>(o => o.UseInMemoryDatabase(dbName));
            services.AddScoped<ICopyJournal, CopyJournal>();
            using var provider = services.BuildServiceProvider();

            var dbContextFactory = new TestDbContextFactory(dbName);
            using (var db = dbContextFactory.CreateDbContext())
                await AddGroupAsync(db);

            var sourceFactory = new FakeMasterEventSourceFactory();
            var channel = System.Threading.Channels.Channel.CreateUnbounded<PublishItem<MasterEvent>>();
            var publishOutput = new ChannelMasterEventPublishOutput(channel.Writer);
            var trigger = new FakeReconciliationTrigger();

            var service = new MasterTrackerService(
                NullLogger<MasterTrackerService>.Instance,
                new ConfigurationBuilder().Build(),
                dbContextFactory,
                sourceFactory,
                publishOutput,
                provider.GetRequiredService<IServiceScopeFactory>(),
                new ServiceHeartbeatTracker(),
                trigger);

            await service.ReconcileSessionsAsync(CancellationToken.None);
            var source = sourceFactory.CreatedSources[0];

            source.EmitConnectedChange(false);
            Assert.That(trigger.RequestCount, Is.EqualTo(0)); // a drop alone must not trigger - Master REST would be unreachable anyway

            source.EmitConnectedChange(true);
            Assert.That(trigger.RequestCount, Is.EqualTo(1));
        }

        [Test]
        public async Task ExecuteAsync_RecordsAHeartbeatEachLoopIteration()
        {
            // Regression guard for the reliability watchdog (doc/Feature Reliability Monitoring/IMPROVEMENTS.md) -
            // every config-watch loop iteration, successful or not, must record that this service is alive.
            using var fixture = new Fixture();
            using var cts = new CancellationTokenSource();
            var task = fixture.Service.ExecuteAsync(cts.Token);

            await Task.Delay(TimeSpan.FromMilliseconds(200));
            cts.Cancel();
            await task;

            Assert.That(fixture.HeartbeatTracker.GetHeartbeats(), Contains.Key(ServiceHeartbeatNames.MasterTracker));
        }
    }
}
