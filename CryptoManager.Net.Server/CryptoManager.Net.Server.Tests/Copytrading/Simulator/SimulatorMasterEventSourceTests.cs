using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Copytrading.Simulator;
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

namespace CryptoManager.Net.Server.Tests.Copytrading.Simulator
{
    /// <summary>
    /// Exercises SimulatorMasterEventSource through the REAL MasterTrackerService session-management loop
    /// (not a fake) - the same depth MasterTrackerServiceTests already establishes as this codebase's
    /// convention for "does the real engine react correctly", stopping at the published MasterEvent channel
    /// rather than also wiring up CopyEngineService/CopyTradeExecutor.
    /// </summary>
    public class SimulatorMasterEventSourceTests
    {
        private static readonly DateTime _now = DateTime.UtcNow;

        private sealed class Fixture : IDisposable
        {
            public MasterTrackerService TrackerService { get; }
            public Channel<PublishItem<MasterEvent>> Channel { get; }
            public TestDbContextFactory DbContextFactory { get; }
            private readonly ServiceProvider _provider;

            public Fixture(Dictionary<string, string?>? configValues = null)
            {
                var dbName = Guid.NewGuid().ToString();
                var services = new ServiceCollection();
                services.AddDbContext<TrackerContext>(o => o.UseInMemoryDatabase(dbName));
                services.AddScoped<ICopyJournal, CopyJournal>();
                _provider = services.BuildServiceProvider();

                DbContextFactory = new TestDbContextFactory(dbName);
                Channel = System.Threading.Channels.Channel.CreateUnbounded<PublishItem<MasterEvent>>();
                var publishOutput = new ChannelMasterEventPublishOutput(Channel.Writer);
                // Defaults fast-mode pacing to instant so the deadline-polling loops below stay fast and
                // deterministic - production's own default (Simulator:FastModeStepDelaySeconds, 2s) is a
                // dashboard-visibility nicety these tests don't need and can't afford timing-wise. A test can
                // still override it explicitly via configValues if it specifically wants to exercise pacing.
                var mergedConfigValues = new Dictionary<string, string?> { ["Simulator:FastModeStepDelaySeconds"] = "0" };
                foreach (var kvp in configValues ?? new Dictionary<string, string?>())
                    mergedConfigValues[kvp.Key] = kvp.Value;
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(mergedConfigValues).Build();
                var telegramNotifier = new TelegramNotifier(new HttpClient(), configuration, NullLogger<TelegramNotifier>.Instance);

                var simulatorEventSourceFactory = new SimulatorMasterEventSourceFactory(DbContextFactory, telegramNotifier, NullLoggerFactory.Instance, configuration);

                TrackerService = new MasterTrackerService(
                    NullLogger<MasterTrackerService>.Instance,
                    configuration,
                    DbContextFactory,
                    simulatorEventSourceFactory,
                    publishOutput,
                    _provider.GetRequiredService<IServiceScopeFactory>(),
                    new ServiceHeartbeatTracker());
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public void Dispose() => _provider.Dispose();
        }

        private static async Task<(UserApiKey Master, CopyGroup Group, CopyLink Link, UserApiKey Child)> SeedGroupAsync(TrackerContext db, string childExchange = "Simulator", string childEnvironment = "demo")
        {
            var master = new UserApiKey { UserId = 1, Name = "SimMaster", Exchange = "Simulator", Key = "n/a", Secret = "n/a" };
            var child = new UserApiKey { UserId = 1, Name = "Child", Exchange = childExchange, Environment = childEnvironment, Key = "n/a", Secret = "n/a" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = 1, Name = "SimGroup", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = _now, UpdatedAt = _now };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1m, Enabled = true };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (master, group, link, child);
        }

        private static async Task<SimulatorPlan> SeedPlanAsync(TrackerContext db, int masterAccountId, params SimulatorPlanEntry[] entries)
        {
            var plan = new SimulatorPlan { UserApiKeyId = masterAccountId, Name = "Plan", SourceFileName = "plan.csv", ImportedAt = _now, Entries = entries.ToList() };
            db.SimulatorPlans.Add(plan);
            await db.SaveChangesAsync();
            return plan;
        }

        private static SimulatorPlanEntry EntryRow(int seq, SimulatorPlanEventType type, SharedPositionSide side, decimal qty, decimal price, string orderId, DateTime? timestamp = null) => new()
        {
            SequenceNumber = seq,
            Timestamp = timestamp ?? _now,
            EventType = type,
            Symbol = "BTCUSDT",
            BaseAsset = "BTC",
            QuoteAsset = "USDT",
            PositionSide = side,
            Qty = qty,
            Price = price,
            ExchangeOrderId = orderId
        };

        [Test]
        public async Task ReconcileSessionsAsync_SimulatorMasterWithPlan_ReplaysEntryAndExitAsMasterEvents()
        {
            using var fixture = new Fixture();
            CopyGroup group;
            using (var db = fixture.CreateDbContext())
            {
                (var master, group, _, _) = await SeedGroupAsync(db);
                await SeedPlanAsync(db, master.Id,
                    EntryRow(1, SimulatorPlanEventType.Entry, SharedPositionSide.Long, 1m, 50000m, "order-1", _now.AddMinutes(-10)),
                    EntryRow(2, SimulatorPlanEventType.Exit, SharedPositionSide.Long, 1m, 55000m, "order-2", _now));
            }

            await fixture.TrackerService.ReconcileSessionsAsync(CancellationToken.None);

            // The replay loop is detached (StartAsync returns once kicked off, not once finished) - give it
            // a moment to run; both entries fire back-to-back with no artificial delay (fast mode, Simulator
            // Child) so this should complete almost immediately.
            var published = new List<MasterEvent>();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (published.Count < 2 && DateTime.UtcNow < deadline)
            {
                if (fixture.Channel.Reader.TryRead(out var item))
                    published.AddRange(item.Data);
                else
                    await Task.Delay(20);
            }

            Assert.That(published, Has.Count.EqualTo(2));
            Assert.That(published[0].Type, Is.EqualTo(MasterEventType.EntryFilled));
            Assert.That(published[0].Qty, Is.EqualTo(1m));
            Assert.That(published[0].Price, Is.EqualTo(50000m));
            Assert.That(published[1].Type, Is.EqualTo(MasterEventType.ExitFilled));
            Assert.That(published[1].Price, Is.EqualTo(55000m));

            // Replay reached the end of the plan - group must flip to Paused so the UI/anyone polling can
            // tell "finished" apart from "silently stuck".
            using var verifyDb = fixture.CreateDbContext();
            var deadline2 = DateTime.UtcNow.AddSeconds(5);
            CopyGroup? finalGroup = null;
            while (DateTime.UtcNow < deadline2)
            {
                finalGroup = await verifyDb.CopyGroups.AsNoTracking().SingleAsync(x => x.Id == group.Id);
                if (finalGroup.Status == CopyGroupStatus.Paused)
                    break;
                await Task.Delay(20);
            }
            Assert.That(finalGroup!.Status, Is.EqualTo(CopyGroupStatus.Paused));
            Assert.That(await verifyDb.CopyJournalEntries.AnyAsync(x => x.EventType == CopyJournalEventType.SimulatorReplayCompleted), Is.True);
        }

        [Test]
        public async Task ReconcileSessionsAsync_GroupReactivatedAfterCompletion_ReplaysAllEntriesAgain()
        {
            // Regression: MasterTrackerService's own dedup (ProcessedMasterEvents, keyed by
            // (CopyGroupId, ExchangeEventId)) exists to survive a process restart re-delivering the same
            // real exchange fill. A Simulator plan's ExchangeOrderIds are fixed and reused every run, so
            // re-activating the same group a second time to replay the same plan again (e.g. after tweaking
            // the Copy config) previously hit that same dedup and silently produced zero events, with no
            // error anywhere - confirmed live, up to four re-activations in a row all silently no-op'd.
            using var fixture = new Fixture();
            CopyGroup group;
            using (var db = fixture.CreateDbContext())
            {
                (var master, group, _, _) = await SeedGroupAsync(db);
                await SeedPlanAsync(db, master.Id,
                    EntryRow(1, SimulatorPlanEventType.Entry, SharedPositionSide.Long, 1m, 50000m, "order-1", _now.AddMinutes(-10)),
                    EntryRow(2, SimulatorPlanEventType.Exit, SharedPositionSide.Long, 1m, 55000m, "order-2", _now));
            }

            await fixture.TrackerService.ReconcileSessionsAsync(CancellationToken.None);

            var deadline = DateTime.UtcNow.AddSeconds(5);
            var firstRun = new List<MasterEvent>();
            while (firstRun.Count < 2 && DateTime.UtcNow < deadline)
            {
                if (fixture.Channel.Reader.TryRead(out var item))
                    firstRun.AddRange(item.Data);
                else
                    await Task.Delay(20);
            }
            Assert.That(firstRun, Has.Count.EqualTo(2), "sanity check: the first run must produce both events before re-activating");

            // Mirrors reality: MasterTrackerService's own 30s config-watch loop runs continuously in
            // production, so it always gets at least one pass over the Paused group (dropping it from its
            // internal _sessions tracking) before a user could possibly re-activate it by hand. Without this
            // intermediate reconcile, _sessions would still think a (finished) session is running for this
            // group and StartSessionAsync would never be called again - a test-harness gap, not a real one.
            await fixture.TrackerService.ReconcileSessionsAsync(CancellationToken.None);

            using (var db = fixture.CreateDbContext())
            {
                var tracked = await db.CopyGroups.SingleAsync(x => x.Id == group.Id);
                Assert.That(tracked.Status, Is.EqualTo(CopyGroupStatus.Paused), "sanity check: replay #1 must have finished (and paused the group) before re-activating it");
                tracked.Status = CopyGroupStatus.Active;
                await db.SaveChangesAsync();
            }

            await fixture.TrackerService.ReconcileSessionsAsync(CancellationToken.None);

            var secondRun = new List<MasterEvent>();
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (secondRun.Count < 2 && DateTime.UtcNow < deadline)
            {
                if (fixture.Channel.Reader.TryRead(out var item))
                    secondRun.AddRange(item.Data);
                else
                    await Task.Delay(20);
            }

            Assert.That(secondRun, Has.Count.EqualTo(2), "re-activating the same group must replay the same plan again, not silently no-op");
            Assert.That(secondRun[0].Type, Is.EqualTo(MasterEventType.EntryFilled));
            Assert.That(secondRun[1].Type, Is.EqualTo(MasterEventType.ExitFilled));

            // Root-cause check, not just the symptom: CopyTradeExecutor keys its own (independent) dedup off
            // (CopyLinkId, MasterOrderId) - clearing MasterTrackerService's ProcessedMasterEvents alone isn't
            // enough, since a pre-existing CopyTrade row for the plan's fixed "order-1" would still make the
            // second run look like a duplicate to THAT layer too. Each run's emitted ExchangeOrderId must
            // differ so it never collides with a prior run's row.
            Assert.That(secondRun[0].ExchangeOrderId, Is.Not.EqualTo(firstRun[0].ExchangeOrderId));
            Assert.That(secondRun[1].ExchangeOrderId, Is.Not.EqualTo(firstRun[1].ExchangeOrderId));
        }

        [Test]
        public async Task ReconcileSessionsAsync_EnabledChildIsLive_RefusesToStartAndLogsError()
        {
            using var fixture = new Fixture();
            using (var db = fixture.CreateDbContext())
            {
                (var master, _, _, _) = await SeedGroupAsync(db, childExchange: "Bybit", childEnvironment: "live");
                await SeedPlanAsync(db, master.Id, EntryRow(1, SimulatorPlanEventType.Entry, SharedPositionSide.Long, 1m, 50000m, "order-1"));
            }

            await fixture.TrackerService.ReconcileSessionsAsync(CancellationToken.None);

            // No bypass exists - the session must never have started, so nothing gets published even after
            // waiting past the point a real replay would have fired.
            await Task.Delay(200);
            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.CopyJournalEntries.AnyAsync(x => x.EventType == CopyJournalEventType.SimulatorReplayRefused && x.Level == CopyJournalLevel.Error), Is.True);
        }

        [Test]
        public async Task ReconcileSessionsAsync_NoPlanImported_DoesNotStartSession()
        {
            using var fixture = new Fixture();
            using (var db = fixture.CreateDbContext())
                await SeedGroupAsync(db);

            await fixture.TrackerService.ReconcileSessionsAsync(CancellationToken.None);

            await Task.Delay(200);
            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }
    }
}
