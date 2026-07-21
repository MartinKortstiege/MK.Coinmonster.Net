using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Diagnostics;
using System.Threading.Channels;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class CopyEngineServiceTests
    {
        private sealed class Fixture : IDisposable
        {
            public CopyEngineService Service { get; }
            public FakeExchangeState ExchangeState { get; }
            public TestDbContextFactory DbContextFactory { get; }

            private readonly ServiceProvider _provider;
            private readonly Channel<PublishItem<MasterEvent>> _channel;

            public Fixture(string? dbName = null, FakeExchangeState? exchangeState = null)
            {
                dbName ??= Guid.NewGuid().ToString();
                var services = new ServiceCollection();
                services.AddLogging();
                services.AddDbContext<TrackerContext>(o => o.UseInMemoryDatabase(dbName));
                services.AddScoped<ICopyJournal, CopyJournal>();
                services.AddScoped<IAccountResolver, AccountResolver>();
                services.AddSingleton<VolumeCalculator>();
                services.AddScoped<CopyTradeExecutor>();

                ExchangeState = exchangeState ?? new FakeExchangeState();
                services.AddSingleton<IChildTradingClientFactory>(new FakeChildTradingClientFactory(ExchangeState));

                var configuration = new ConfigurationBuilder().Build();
                services.AddSingleton<IConfiguration>(configuration);

                _provider = services.BuildServiceProvider();

                DbContextFactory = new TestDbContextFactory(dbName);
                _channel = Channel.CreateUnbounded<PublishItem<MasterEvent>>();
                var processInput = new ChannelMasterEventProcessInput(_channel.Reader);

                Service = new CopyEngineService(
                    NullLogger<CopyEngineService>.Instance,
                    configuration,
                    DbContextFactory,
                    processInput,
                    _provider.GetRequiredService<IServiceScopeFactory>());
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public Task PublishAsync(MasterEvent evt) => _channel.Writer.WriteAsync(new PublishItem<MasterEvent>(evt.Symbol) { Data = [evt] }).AsTask();

            public void Dispose() => _provider.Dispose();
        }

        private static async Task WaitForAsync(Func<Task<bool>> condition, int timeoutMs = 5000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (await condition())
                    return;
                await Task.Delay(25);
            }
            Assert.Fail("Condition not met within timeout");
        }

        private static async Task<(int GroupId, int Link1Id, int Link2Id)> SeedGroupWithTwoLinksAsync(TrackerContext db, decimal factor1, decimal factor2)
        {
            var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child1 = new UserApiKey { UserId = 1, Name = "Child1", Exchange = "Bybit", Key = "c1k", Secret = "c1s" };
            var child2 = new UserApiKey { UserId = 1, Name = "Child2", Exchange = "Bybit", Key = "c2k", Secret = "c2s" };
            db.UserApiKeys.AddRange(master, child1, child2);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = 1, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.Spot, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link1 = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child1.Id, Factor = factor1, Enabled = true };
            var link2 = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child2.Id, Factor = factor2, Enabled = true };
            db.CopyLinks.AddRange(link1, link2);
            await db.SaveChangesAsync();

            return (group.Id, link1.Id, link2.Id);
        }

        private static MasterEvent EntryEvent(int groupId, string orderId = "master-order-1", string symbol = "BTCUSDT", decimal qty = 1.0m, decimal price = 50000m)
            => new MasterEvent { GroupId = groupId, MasterAccountId = 1, Symbol = symbol, BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.EntryFilled, Qty = qty, Price = price, ExchangeOrderId = orderId, Timestamp = DateTime.UtcNow };

        [Test]
        public async Task EntryFilled_TwoLinksWithDifferentFactors_BothCopiedWithCorrectRounding()
        {
            using var fixture = new Fixture();
            int groupId, link1Id, link2Id;
            using (var db = fixture.CreateDbContext())
                (groupId, link1Id, link2Id) = await SeedGroupWithTwoLinksAsync(db, 1.0m, 2.0m);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(EntryEvent(groupId));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.Status == CopyTradeStatus.Copied) == 2;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            var trades = await verifyDb.CopyTrades.ToListAsync();
            Assert.That(trades, Has.Count.EqualTo(2));
            Assert.That(trades.Single(x => x.CopyLinkId == link1Id).ChildQty, Is.EqualTo(1.0m));
            Assert.That(trades.Single(x => x.CopyLinkId == link2Id).ChildQty, Is.EqualTo(2.0m));
        }

        [Test]
        public async Task EntryFilled_RedeliveredAfterSimulatedRestart_DoesNotPlaceDuplicateOrder()
        {
            var dbName = Guid.NewGuid().ToString();
            var exchangeState = new FakeExchangeState();
            exchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));

            int groupId;
            using (var fixture1 = new Fixture(dbName, exchangeState))
            {
                using (var db = fixture1.CreateDbContext())
                {
                    (groupId, _, _) = await SeedGroupWithTwoLinksAsync(db, 1.0m, 1.0m);
                }

                using var cts1 = new CancellationTokenSource();
                var serviceTask1 = fixture1.Service.ExecuteAsync(cts1.Token);

                await fixture1.PublishAsync(EntryEvent(groupId));

                await WaitForAsync(async () =>
                {
                    using var db = fixture1.CreateDbContext();
                    return await db.CopyTrades.CountAsync(x => x.Status == CopyTradeStatus.Copied) == 2;
                });

                cts1.Cancel();
                try { await serviceTask1; } catch (OperationCanceledException) { }
            }

            // Simulate a process restart: brand new service/executor set, same DB + same exchange state.
            using (var fixture2 = new Fixture(dbName, exchangeState))
            {
                using var cts2 = new CancellationTokenSource();
                var serviceTask2 = fixture2.Service.ExecuteAsync(cts2.Token);

                await fixture2.PublishAsync(EntryEvent(groupId)); // same master order id redelivered

                // Give the (no-op) redelivery time to be processed - poll a stable condition instead of a fixed sleep.
                await WaitForAsync(async () =>
                {
                    using var db = fixture2.CreateDbContext();
                    return await db.CopyJournalEntries.CountAsync(x => x.EventType == CopyJournalEventType.Rejected) >= 2;
                });

                cts2.Cancel();
                try { await serviceTask2; } catch (OperationCanceledException) { }
            }

            using var verifyDb = new TestDbContextFactory(dbName).CreateDbContext();
            Assert.That(await verifyDb.CopyTrades.CountAsync(), Is.EqualTo(2)); // still exactly one CopyTrade row per link
            Assert.That(exchangeState.Orders, Has.Count.EqualTo(2)); // still exactly one order per link on the "exchange"
        }

        [Test]
        public async Task EntryFilled_OneLinkTooSmallVolume_ThatLinkRejectedOtherLinkCopied()
        {
            using var fixture = new Fixture();
            int groupId, tooSmallLinkId, normalLinkId;
            using (var db = fixture.CreateDbContext())
                (groupId, tooSmallLinkId, normalLinkId) = await SeedGroupWithTwoLinksAsync(db, 0.0000001m, 1.0m);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, MinTradeQuantity: 0.001m, MinNotionalValue: null, QuantityStep: 0.0001m, QuantityDecimals: 4));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(EntryEvent(groupId));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.Status == CopyTradeStatus.Copied || x.Status == CopyTradeStatus.Rejected) == 2;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            var tooSmallTrade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == tooSmallLinkId);
            var normalTrade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == normalLinkId);

            Assert.That(tooSmallTrade.Status, Is.EqualTo(CopyTradeStatus.Rejected));
            Assert.That(tooSmallTrade.RejectReasonCode, Is.EqualTo(nameof(VolumeRejectCode.MinOrderSize)));
            Assert.That(normalTrade.Status, Is.EqualTo(CopyTradeStatus.Copied));
        }

        [Test]
        public async Task FullLifecycle_EntryThenExit_JournalShowsCopiedThenClosed()
        {
            using var fixture = new Fixture();
            int groupId, linkId;
            using (var db = fixture.CreateDbContext())
            {
                var (gId, l1, _) = await SeedGroupWithTwoLinksAsync(db, 1.0m, 1.0m);
                groupId = gId;
                linkId = l1;
            }

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(EntryEvent(groupId));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.CopyLinkId == linkId && x.Status == CopyTradeStatus.Copied) == 1;
            });

            var exitEvent = new MasterEvent { GroupId = groupId, MasterAccountId = 1, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.ExitFilled, Qty = 1.0m, Price = 51000m, ExchangeOrderId = "master-order-1-exit", Timestamp = DateTime.UtcNow };
            await fixture.PublishAsync(exitEvent);

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.CopyLinkId == linkId && x.Status == CopyTradeStatus.Closed) == 1;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            var journalTypes = await verifyDb.CopyJournalEntries
                .Where(x => x.CopyGroupId == groupId)
                .OrderBy(x => x.Timestamp)
                .Select(x => x.EventType)
                .ToListAsync();

            Assert.That(journalTypes, Does.Contain(CopyJournalEventType.Copied));
            Assert.That(journalTypes, Does.Contain(CopyJournalEventType.Closed));
            Assert.That(journalTypes.IndexOf(CopyJournalEventType.Copied), Is.LessThan(journalTypes.IndexOf(CopyJournalEventType.Closed)));
        }
    }
}
