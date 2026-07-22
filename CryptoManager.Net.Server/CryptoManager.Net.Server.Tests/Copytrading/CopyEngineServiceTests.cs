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

            public Fixture(string? dbName = null, FakeExchangeState? exchangeState = null, Dictionary<string, string?>? configOverrides = null)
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

                var configuration = new ConfigurationBuilder().AddInMemoryCollection(configOverrides ?? new Dictionary<string, string?>()).Build();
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

        private static async Task<(int GroupId, int LinkId, int ChildAccountId)> SeedFuturesGroupWithOneLinkAsync(TrackerContext db)
        {
            var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = 1, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = 1, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1.0m, Enabled = true };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, child.Id);
        }

        private static MasterEvent TpSlEvent(int groupId, MasterEventType type, decimal price, decimal masterEntryPrice, string symbol = "BTCUSDT", string exchangeOrderId = "BTCUSDT|Long|2024-01-01T00:00:00.0000000Z")
            => new MasterEvent { GroupId = groupId, MasterAccountId = 1, Symbol = symbol, BaseAsset = "BTC", QuoteAsset = "USDT", Type = type, Price = price, MasterEntryPrice = masterEntryPrice, ExchangeOrderId = exchangeOrderId, Timestamp = DateTime.UtcNow };

        private static MasterEvent EntryOrderEvent(int groupId, MasterEventType type, decimal price, decimal qty, string orderId = "master-order-1", string symbol = "BTCUSDT")
            => new MasterEvent { GroupId = groupId, MasterAccountId = 1, Symbol = symbol, BaseAsset = "BTC", QuoteAsset = "USDT", Type = type, Qty = qty, Price = price, ExchangeOrderId = orderId, Timestamp = DateTime.UtcNow };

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

        [Test]
        public async Task ExitFilled_TwoIndependentSourcesForTheSameClose_OnlyOneOrderPlaced()
        {
            // Prompt 2.2: an order-fill-derived ExitFilled (MasterOrderClassifier.ClassifyFuturesOrder) and a
            // position-diff-derived one (ClassifyPositionDiff, size dropped to zero) are two independent
            // detection sources for the exact same real-world close - they carry different ExchangeOrderIds
            // (a real order id vs. a synthetic "{Symbol}|{PositionSide}|{UpdateTime}" key) so neither is
            // deduped away by ProcessedMasterEvents upstream. Whichever CopyEngineService processes first
            // must actually close the trade; the second must be a safe, idempotent no-op - not a second
            // reduce-only order against an already-flat position.
            using var fixture = new Fixture();
            int groupId, linkId;
            using (var db = fixture.CreateDbContext())
            {
                // Single link deliberately (not SeedGroupWithTwoLinksAsync) - this test isolates the
                // per-trade idempotency property; with two links each would legitimately get its own close
                // order, which would make a plain order-count assertion ambiguous.
                var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
                var child = new UserApiKey { UserId = 1, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
                db.UserApiKeys.AddRange(master, child);
                await db.SaveChangesAsync();

                var group = new CopyGroup { UserId = 1, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.Spot, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
                db.CopyGroups.Add(group);
                await db.SaveChangesAsync();

                var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1.0m, Enabled = true };
                db.CopyLinks.Add(link);
                await db.SaveChangesAsync();

                groupId = group.Id;
                linkId = link.Id;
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

            var orderFillExit = new MasterEvent { GroupId = groupId, MasterAccountId = 1, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.ExitFilled, Qty = 1.0m, Price = 51000m, ExchangeOrderId = "master-order-1-exit", Timestamp = DateTime.UtcNow };
            var positionDiffExit = new MasterEvent { GroupId = groupId, MasterAccountId = 1, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.ExitFilled, Qty = 1.0m, Price = 51000m, ExchangeOrderId = "BTCUSDT|Long|2024-01-01T00:00:00.0000000Z", Timestamp = DateTime.UtcNow };

            await fixture.PublishAsync(orderFillExit);
            await fixture.PublishAsync(positionDiffExit);

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.CopyLinkId == linkId && x.Status == CopyTradeStatus.Closed) == 1;
            });

            // Give the (no-op) second ExitFilled time to be processed - the group worker is single-consumer
            // and sequential, so by the time the trade is observed Closed above, the second event has either
            // already run its no-op or is next in line; wait for the channel to drain either way.
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyJournalEntries.CountAsync(x => x.CopyTradeId != null && x.EventType == CopyJournalEventType.Closed) >= 1;
            });
            await Task.Delay(200); // let a possible second (no-op) pass finish before asserting no side effect happened

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            Assert.That(fixture.ExchangeState.Orders.Count(x => x.Side == SharedOrderSide.Sell), Is.EqualTo(1)); // exactly one exit order, not two
        }

        [Test]
        public async Task TpSet_TranslatesMasterPercentageOffsetOntoChildEntryPriceAndPersists()
        {
            // Prompt 2.3: Child entry (51000) deliberately differs from Master entry (50000) - simulated
            // slippage. Master's TP is 10% above its own entry (55000). The Child must get a TP that is also
            // 10% above ITS OWN entry (56100), not the raw Master price of 55000.
            using var fixture = new Fixture();
            int groupId, linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (groupId, linkId, childAccountId) = await SeedFuturesGroupWithOneLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(EntryEvent(groupId, price: 50000m));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.CopyLinkId == linkId && x.Status == CopyTradeStatus.Copied) == 1;
            });

            // Simulate the Child having actually filled at a slightly different price than the Master.
            using (var db = fixture.CreateDbContext())
            {
                var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId);
                trade.ChildEntryPrice = 51000m;
                await db.SaveChangesAsync();
            }

            await fixture.PublishAsync(TpSlEvent(groupId, MasterEventType.TpSet, price: 55000m, masterEntryPrice: 50000m));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId);
                return trade.TpPrice != null;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            var verifyTrade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId);
            Assert.That(verifyTrade.TpPrice, Is.EqualTo(56100m)); // 51000 * 1.10
            Assert.That(verifyTrade.ChildTpOrderId, Is.Not.Null);

            var childPosition = fixture.ExchangeState.PositionsFor(childAccountId).Single(x => x.Symbol == "BTCUSDT");
            Assert.That(childPosition.TakeProfitPrice, Is.EqualTo(56100m));
        }

        [Test]
        public async Task SlMoved_UpdatesChildPositionAndCopyTrade()
        {
            using var fixture = new Fixture();
            int groupId, linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (groupId, linkId, childAccountId) = await SeedFuturesGroupWithOneLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(EntryEvent(groupId, price: 50000m));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.CopyLinkId == linkId && x.Status == CopyTradeStatus.Copied) == 1;
            });

            // Master SL 5% below entry (47500), then moved to 8% below entry (46000).
            await fixture.PublishAsync(TpSlEvent(groupId, MasterEventType.SlSet, price: 47500m, masterEntryPrice: 50000m));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return (await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).SlPrice != null;
            });

            await fixture.PublishAsync(TpSlEvent(groupId, MasterEventType.SlMoved, price: 46000m, masterEntryPrice: 50000m));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return (await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).SlPrice == 46000m;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            var childPosition = fixture.ExchangeState.PositionsFor(childAccountId).Single(x => x.Symbol == "BTCUSDT");
            Assert.That(childPosition.StopLossPrice, Is.EqualTo(46000m)); // Child entry == Master entry here (no simulated slippage), so 1:1
        }

        [Test]
        public async Task TpCancelled_ClearsChildPositionAndCopyTradeFields()
        {
            using var fixture = new Fixture();
            int groupId, linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (groupId, linkId, childAccountId) = await SeedFuturesGroupWithOneLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(EntryEvent(groupId, price: 50000m));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.CopyLinkId == linkId && x.Status == CopyTradeStatus.Copied) == 1;
            });

            await fixture.PublishAsync(TpSlEvent(groupId, MasterEventType.TpSet, price: 55000m, masterEntryPrice: 50000m));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return (await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).TpPrice != null;
            });

            await fixture.PublishAsync(TpSlEvent(groupId, MasterEventType.TpCancelled, price: 0m, masterEntryPrice: 50000m));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return (await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).TpPrice == null;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            var verifyTrade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId);
            Assert.That(verifyTrade.TpPrice, Is.Null);
            Assert.That(verifyTrade.ChildTpOrderId, Is.Null);

            var childPosition = fixture.ExchangeState.PositionsFor(childAccountId).Single(x => x.Symbol == "BTCUSDT");
            Assert.That(childPosition.TakeProfitPrice, Is.Null);
        }

        [Test]
        public async Task TpTriggerClosesPosition_IntegratesCleanlyWithExitPath()
        {
            // Prompt 2.3 bullet 5 / integration with 2.2: when a Master TP actually triggers, Bybit reports it
            // as a normal reduce-only Futures order fill - MasterOrderClassifier.ClassifyFuturesOrder already
            // classifies that as ExitFilled regardless of the StopOrderType Bybit attaches to it (see that
            // method's own comment). This must close the trade via the *same* HandleExitFilledAsync path used
            // for any other close, with no separate "TP order" handling and no double-processing.
            using var fixture = new Fixture();
            int groupId, linkId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (groupId, linkId, childAccountId) = await SeedFuturesGroupWithOneLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(EntryEvent(groupId, price: 50000m));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.CopyLinkId == linkId && x.Status == CopyTradeStatus.Copied) == 1;
            });

            await fixture.PublishAsync(TpSlEvent(groupId, MasterEventType.TpSet, price: 55000m, masterEntryPrice: 50000m));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return (await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).TpPrice != null;
            });

            // The TP trigger itself, as CopyEngineService would actually receive it: an ExitFilled classified
            // from a reduce-only order fill (ClassifyFuturesOrder), carrying a real exchange order id - not
            // the synthetic "{Symbol}|{PositionSide}|..." id a position-diff-derived ExitFilled would use.
            var tpTriggerExit = new MasterEvent { GroupId = groupId, MasterAccountId = 1, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.ExitFilled, Qty = 1.0m, Price = 55000m, ExchangeOrderId = "master-tp-trigger-order", Timestamp = DateTime.UtcNow };
            await fixture.PublishAsync(tpTriggerExit);

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return (await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).Status == CopyTradeStatus.Closed;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            var childPosition = fixture.ExchangeState.PositionsFor(childAccountId).Single(x => x.Symbol == "BTCUSDT");
            Assert.That(childPosition.TakeProfitPrice, Is.Null); // best-effort cleanup cleared it via CancelPositionTpSlAsync
            Assert.That(fixture.ExchangeState.Orders.Count(x => x.Side == SharedOrderSide.Sell), Is.EqualTo(1)); // exactly one close order, not a separate "TP order" path
        }

        // --- Entry-order mirroring (Prompt 2.4) ---

        [Test]
        public async Task EntryOrderPlaced_MirrorsAsOpenChildLimitOrder()
        {
            using var fixture = new Fixture();
            int groupId, linkId;
            using (var db = fixture.CreateDbContext())
                (groupId, linkId, _) = await SeedFuturesGroupWithOneLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(EntryOrderEvent(groupId, MasterEventType.EntryOrderPlaced, price: 50000m, qty: 1.0m));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.CopyLinkId == linkId && x.Status == CopyTradeStatus.Pending && x.ChildEntryOrderId != null) == 1;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId);
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Pending));
            Assert.That(trade.ChildQty, Is.EqualTo(1.0m));

            var childOrder = fixture.ExchangeState.Orders.Single();
            Assert.That(childOrder.Type, Is.EqualTo(SharedOrderType.Limit));
            Assert.That(childOrder.Status, Is.EqualTo(SharedOrderStatus.Open));
            Assert.That(childOrder.Price, Is.EqualTo(50000m));
        }

        [Test]
        public async Task EntryOrderMoved_CancelsAndReplacesChildLimitOrderAtNewPrice()
        {
            using var fixture = new Fixture();
            int groupId, linkId;
            using (var db = fixture.CreateDbContext())
                (groupId, linkId, _) = await SeedFuturesGroupWithOneLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(EntryOrderEvent(groupId, MasterEventType.EntryOrderPlaced, price: 50000m, qty: 1.0m));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.CopyLinkId == linkId && x.ChildEntryOrderId != null) == 1;
            });

            await fixture.PublishAsync(EntryOrderEvent(groupId, MasterEventType.EntryOrderMoved, price: 51000m, qty: 1.0m));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId);
                return trade.MasterEntryPrice == 51000m;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            Assert.That(fixture.ExchangeState.Orders.Count(x => x.Status == SharedOrderStatus.Canceled), Is.EqualTo(1)); // original cancelled
            var replacement = fixture.ExchangeState.Orders.Single(x => x.Status == SharedOrderStatus.Open);
            Assert.That(replacement.Price, Is.EqualTo(51000m));

            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId);
            Assert.That(trade.ChildEntryOrderId, Is.EqualTo(replacement.OrderId));
            Assert.That(trade.EntryAmendCount, Is.EqualTo(1));
        }

        [Test]
        public async Task EntryOrderCancelled_CancelsChildLimitOrderAndMarksTradeCancelled()
        {
            using var fixture = new Fixture();
            int groupId, linkId;
            using (var db = fixture.CreateDbContext())
                (groupId, linkId, _) = await SeedFuturesGroupWithOneLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(EntryOrderEvent(groupId, MasterEventType.EntryOrderPlaced, price: 50000m, qty: 1.0m));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.CopyLinkId == linkId && x.ChildEntryOrderId != null) == 1;
            });

            await fixture.PublishAsync(EntryOrderEvent(groupId, MasterEventType.EntryOrderCancelled, price: 50000m, qty: 1.0m));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return (await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).Status == CopyTradeStatus.Cancelled;
            });

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            Assert.That(fixture.ExchangeState.Orders.Single().Status, Is.EqualTo(SharedOrderStatus.Canceled));
        }

        [Test]
        public async Task EntryFilled_WhileChildMirroredLimitStillOpen_EscalatesToMarketOrder()
        {
            // Race condition from Prompt 2.4: the Master's Limit order fills before the Child's mirrored
            // Limit order does. HandleEntryFilledAsync must not just leave the Child's order open indefinitely
            // - it cancels it and places a Market order instead, guaranteeing the Child actually gets the position.
            using var fixture = new Fixture(configOverrides: new Dictionary<string, string?>
            {
                ["Copytrading:FillPollAttempts"] = "2",
                ["Copytrading:FillPollDelayMs"] = "10"
            });
            int groupId, linkId;
            using (var db = fixture.CreateDbContext())
                (groupId, linkId, _) = await SeedFuturesGroupWithOneLinkAsync(db);

            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            await fixture.PublishAsync(EntryOrderEvent(groupId, MasterEventType.EntryOrderPlaced, price: 50000m, qty: 1.0m));
            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return await db.CopyTrades.CountAsync(x => x.CopyLinkId == linkId && x.ChildEntryOrderId != null) == 1;
            });

            // The Master's own order fills (real EntryFilled, same MasterOrderId) - the Child's mirrored
            // Limit order (from FakeChildTradingClient.PlaceLimitOrderAsync) never auto-fills, so it's still Open.
            await fixture.PublishAsync(EntryEvent(groupId, price: 50000m));

            await WaitForAsync(async () =>
            {
                using var db = fixture.CreateDbContext();
                return (await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId)).Status == CopyTradeStatus.Copied;
            }, timeoutMs: 10000);

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            Assert.That(fixture.ExchangeState.Orders.Count(x => x.Type == SharedOrderType.Limit && x.Status == SharedOrderStatus.Canceled), Is.EqualTo(1)); // the stale mirrored Limit was cancelled
            Assert.That(fixture.ExchangeState.Orders.Count(x => x.Type == SharedOrderType.Market && x.Status == SharedOrderStatus.Filled), Is.EqualTo(1)); // replaced with exactly one filled Market order

            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId);
            Assert.That(trade.EntryAmendCount, Is.EqualTo(1));
        }
    }
}
