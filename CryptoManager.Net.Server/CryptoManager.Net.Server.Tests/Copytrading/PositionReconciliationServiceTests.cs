using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Diagnostics;
using System.Threading.Channels;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class PositionReconciliationServiceTests
    {
        private sealed class Fixture : IDisposable
        {
            public PositionReconciliationService Service { get; }
            public FakeExchangeState ExchangeState { get; }
            public TestDbContextFactory DbContextFactory { get; }
            public Channel<PublishItem<MasterEvent>> Channel { get; }

            public Fixture(int? reconciliationIntervalSeconds = null)
            {
                var dbName = Guid.NewGuid().ToString();
                DbContextFactory = new TestDbContextFactory(dbName);
                ExchangeState = new FakeExchangeState();
                Channel = System.Threading.Channels.Channel.CreateUnbounded<PublishItem<MasterEvent>>();
                var publishOutput = new ChannelMasterEventPublishOutput(Channel.Writer);

                var configValues = new Dictionary<string, string?>();
                if (reconciliationIntervalSeconds != null)
                    configValues["Copytrading:ReconciliationIntervalSeconds"] = reconciliationIntervalSeconds.Value.ToString();
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(configValues).Build();

                Service = new PositionReconciliationService(
                    NullLogger<PositionReconciliationService>.Instance,
                    configuration,
                    DbContextFactory,
                    new FakeChildTradingClientFactory(ExchangeState),
                    publishOutput);
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public void Dispose()
            {
            }
        }

        private static async Task<(int GroupId, int LinkId, int MasterAccountId)> SeedGroupWithLinkAsync(
            TrackerContext db, bool linkEnabled = true, CopyGroupStatus groupStatus = CopyGroupStatus.Active, TradingMode mode = TradingMode.PerpetualLinear)
        {
            var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = 1, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = 1, Name = "G", MasterAccountId = master.Id, MasterTradingMode = mode, Status = groupStatus, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1.0m, Enabled = linkEnabled };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, master.Id);
        }

        private static CopyTrade OpenTrade(int linkId, string symbol, string masterOrderId)
            => new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = masterOrderId,
                Symbol = symbol,
                Side = SharedOrderSide.Buy,
                MasterQty = 1m,
                MasterEntryPrice = 100m,
                ChildQty = 1m,
                ChildEntryPrice = 100m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            };

        private static SharedPosition Position(string baseAsset, string quoteAsset, decimal size, SharedPositionSide side)
            => new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset), $"{baseAsset}{quoteAsset}", size, DateTime.UtcNow) { PositionSide = side };

        private static CopyTrade PendingEntryOrderTrade(int linkId, string masterOrderId, string childOrderId, decimal masterEntryPrice, decimal masterQty)
            => new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = masterOrderId,
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = masterQty,
                MasterEntryPrice = masterEntryPrice,
                ChildQty = masterQty,
                ChildEntryOrderId = childOrderId,
                Status = CopyTradeStatus.Pending,
                CreatedAt = DateTime.UtcNow
            };

        [Test]
        public async Task ReconcileAllAsync_ChildOpenButMasterFlat_PublishesSyntheticExitFilled()
        {
            using var fixture = new Fixture();
            int groupId, linkId;
            using (var db = fixture.CreateDbContext())
            {
                (groupId, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }
            // No position seeded on the "exchange" for the Master at all - fully flat.

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            var evt = published!.Data.Single();
            Assert.That(evt.Type, Is.EqualTo(MasterEventType.ExitFilled));
            Assert.That(evt.GroupId, Is.EqualTo(groupId));
            Assert.That(evt.Symbol, Is.EqualTo("BTCUSDT"));
        }

        [Test]
        public async Task ReconcileAllAsync_LiquidationOrAdlWithNoOrderFillOrPositionUpdateAtAll_StillClosesTheChildCopy()
        {
            // Prompt 2.2, bullet 3: models a liquidation/ADL close specifically - no order-fill event ever
            // arrives (MasterOrderClassifier.ClassifyFuturesOrder never fires) and no position-diff event
            // either (ClassifyPositionDiff never even runs for this symbol/side again - the position simply
            // stops being reported, which is exactly Bybit's real behavior per PositionTracker.
            // HandleUpdateAsync, see MasterOrderClassifier.ClassifyPositionDiff's doc comment). This
            // reconciliation sweep is the only one of the three sources that doesn't depend on classifying
            // *why* the Master became flat - it just compares the current REST snapshot, so it catches this
            // case unconditionally.
            using var fixture = new Fixture();
            int groupId, linkId;
            using (var db = fixture.CreateDbContext())
            {
                (groupId, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }
            // Master account's position snapshot for BTCUSDT is simply absent - no zero-size entry, nothing.

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            Assert.That(published!.Data.Single().Type, Is.EqualTo(MasterEventType.ExitFilled));
        }

        [Test]
        public async Task ReconcileAllAsync_ChildOpenAndMasterStillLong_NoEventPublished()
        {
            using var fixture = new Fixture();
            int masterAccountId;
            using (var db = fixture.CreateDbContext())
            {
                int linkId;
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_MasterHasOnlyShortForSymbol_ChildLongCopyStillTreatedAsFlat_PublishesExit()
        {
            // v1 copytrading only ever opens Long child positions (see CopyTradeExecutor.HandleEntryFilledAsync) -
            // a Master Short on the same symbol must not mask a closed Long from reconciliation's perspective.
            using var fixture = new Fixture();
            int masterAccountId;
            using (var db = fixture.CreateDbContext())
            {
                int linkId;
                (_, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 2m, SharedPositionSide.Short));

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            Assert.That(published!.Data.Single().Type, Is.EqualTo(MasterEventType.ExitFilled));
        }

        [Test]
        public async Task ReconcileAllAsync_DisabledLink_NoEventPublished()
        {
            using var fixture = new Fixture();
            using (var db = fixture.CreateDbContext())
            {
                var (_, linkId, _) = await SeedGroupWithLinkAsync(db, linkEnabled: false);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_PausedGroup_NoEventPublished()
        {
            using var fixture = new Fixture();
            using (var db = fixture.CreateDbContext())
            {
                var (_, linkId, _) = await SeedGroupWithLinkAsync(db, groupStatus: CopyGroupStatus.Paused);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_SpotGroup_NeverConsidered()
        {
            using var fixture = new Fixture();
            using (var db = fixture.CreateDbContext())
            {
                var (_, linkId, _) = await SeedGroupWithLinkAsync(db, mode: TradingMode.Spot);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_RepeatedSweepAfterConsumerClosesTrade_StopsPublishing()
        {
            using var fixture = new Fixture();
            int linkId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.True); // divergence found on the first sweep

            // Simulate CopyEngineService/CopyTradeExecutor having processed that synthetic ExitFilled already.
            using (var db = fixture.CreateDbContext())
            {
                var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId);
                trade.Status = CopyTradeStatus.Closed;
                await db.SaveChangesAsync();
            }

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);
            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False); // nothing left marked Copied -> no re-publish
        }

        [Test]
        public async Task ExecuteAsync_RunsAnImmediateSweepBeforeWaitingOnTheTimer()
        {
            // Interval deliberately far longer than the test timeout - only the startup pass could produce this.
            using var fixture = new Fixture(reconciliationIntervalSeconds: 3600);
            using (var db = fixture.CreateDbContext())
            {
                var (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && !fixture.Channel.Reader.TryPeek(out _))
                await Task.Delay(25);

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            Assert.That(published!.Data.Single().Type, Is.EqualTo(MasterEventType.ExitFilled));
        }

        [Test]
        public async Task RequestReconciliation_WakesLoopBeforeTimerIntervalElapses()
        {
            using var fixture = new Fixture(reconciliationIntervalSeconds: 3600);
            int linkId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);

            using var cts = new CancellationTokenSource();
            var serviceTask = fixture.Service.ExecuteAsync(cts.Token);
            await Task.Delay(200); // let the (no-op — nothing seeded yet) startup sweep complete and enter the wait

            using (var db = fixture.CreateDbContext())
            {
                db.CopyTrades.Add(OpenTrade(linkId, "BTCUSDT", "m-1"));
                await db.SaveChangesAsync();
            }

            fixture.Service.RequestReconciliation();

            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && !fixture.Channel.Reader.TryPeek(out _))
                await Task.Delay(25);

            cts.Cancel();
            try { await serviceTask; } catch (OperationCanceledException) { }

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            Assert.That(published!.Data.Single().Type, Is.EqualTo(MasterEventType.ExitFilled));
        }

        // --- TP/SL safety net (Prompt 2.3) ---

        private static async Task<(int GroupId, int LinkId, int MasterAccountId, int ChildAccountId)> SeedGroupWithLinkAndOpenPositionsAsync(TrackerContext db, decimal? tpPrice = null, decimal? slPrice = null)
        {
            var (groupId, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db);
            var childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;

            var trade = OpenTrade(linkId, "BTCUSDT", "m-1");
            trade.TpPrice = tpPrice;
            trade.SlPrice = slPrice;
            db.CopyTrades.Add(trade);
            await db.SaveChangesAsync();

            return (groupId, linkId, masterAccountId, childAccountId);
        }

        [Test]
        public async Task ReconcileAllAsync_DesiredTpMissingOnChild_SetsIt()
        {
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db, tpPrice: 56000m);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long)); // no TP set yet

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            var childPosition = fixture.ExchangeState.PositionsFor(childAccountId).Single();
            Assert.That(childPosition.TakeProfitPrice, Is.EqualTo(56000m));
        }

        [Test]
        public async Task ReconcileAllAsync_ChildTpDriftedFromDesired_CorrectsIt()
        {
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db, tpPrice: 56000m);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long);
            childPosition.TakeProfitPrice = 50000m; // stale/manually changed - well outside tolerance of desired 56000
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.EqualTo(56000m));
        }

        [Test]
        public async Task ReconcileAllAsync_ChildTpWithinTolerance_NotTouched()
        {
            // Absorbs exchange tick-size rounding of a submitted trigger price - a successful set shouldn't
            // immediately look like drift on the very next sweep.
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db, tpPrice: 56000m);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long);
            childPosition.TakeProfitPrice = 56000.01m; // within the 0.1% tolerance
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(0)); // no correction attempted
            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.EqualTo(56000.01m));
        }

        [Test]
        public async Task ReconcileAllAsync_DesiredNullButChildStillHasTp_CancelsIt()
        {
            // Models a previously-failed CancelPositionTpSlAsync call in HandleTpSlEventAsync: CopyTrade.
            // TpPrice is already null (the desired state), but the exchange-side cancel never actually took
            // effect - only reconciliation retries it.
            using var fixture = new Fixture();
            int masterAccountId, childAccountId;
            using (var db = fixture.CreateDbContext())
                (_, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAndOpenPositionsAsync(db, tpPrice: null);

            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long));
            var childPosition = Position("BTC", "USDT", 1m, SharedPositionSide.Long);
            childPosition.TakeProfitPrice = 56000m; // still live on the exchange despite Master having cancelled it
            fixture.ExchangeState.PositionsFor(childAccountId).Add(childPosition);

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.CancelPositionTpSlCallCount, Is.EqualTo(1));
            Assert.That(fixture.ExchangeState.PositionsFor(childAccountId).Single().TakeProfitPrice, Is.Null);
        }

        // --- Open-order safety net (Prompt 2.4) ---

        [Test]
        public async Task ReconcileAllAsync_MasterEntryOrderStillOpenWithDifferentPrice_PublishesSyntheticEntryOrderMoved()
        {
            using var fixture = new Fixture();
            int linkId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(PendingEntryOrderTrade(linkId, "master-order-1", "child-order-1", masterEntryPrice: 50000m, masterQty: 1m));
                await db.SaveChangesAsync();
            }

            // Missed EntryOrderMoved event: Master's own order is still open on the exchange, but at a
            // different price than what CopyTrade last recorded.
            fixture.ExchangeState.Orders.Add(new FakeOrder { OrderId = "master-order-1", BaseAsset = "BTC", QuoteAsset = "USDT", Quantity = 1m, Price = 51000m, Type = SharedOrderType.Limit, Status = SharedOrderStatus.Open });

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            var evt = published!.Data.Single();
            Assert.That(evt.Type, Is.EqualTo(MasterEventType.EntryOrderMoved));
            Assert.That(evt.Price, Is.EqualTo(51000m));
            Assert.That(evt.ExchangeOrderId, Is.EqualTo("master-order-1")); // must be the real Master order id, not a synthetic one - CopyTradeExecutor looks the row up by it
        }

        [Test]
        public async Task ReconcileAllAsync_MasterEntryOrderUnchanged_NoEventPublished()
        {
            using var fixture = new Fixture();
            int linkId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(PendingEntryOrderTrade(linkId, "master-order-1", "child-order-1", masterEntryPrice: 50000m, masterQty: 1m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.Orders.Add(new FakeOrder { OrderId = "master-order-1", BaseAsset = "BTC", QuoteAsset = "USDT", Quantity = 1m, Price = 50000m, Type = SharedOrderType.Limit, Status = SharedOrderStatus.Open });

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out _), Is.False);
        }

        [Test]
        public async Task ReconcileAllAsync_MasterEntryOrderGoneAndFilled_PublishesSyntheticEntryFilled()
        {
            // Missed EntryFilled event (the race condition from the prompt): the Master's order filled and
            // dropped out of the open-orders list, but the Child's mirrored order is still recorded Pending.
            using var fixture = new Fixture();
            int linkId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(PendingEntryOrderTrade(linkId, "master-order-1", "child-order-1", masterEntryPrice: 50000m, masterQty: 1m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.Orders.Add(new FakeOrder { OrderId = "master-order-1", BaseAsset = "BTC", QuoteAsset = "USDT", Quantity = 1m, Price = 50000m, Type = SharedOrderType.Limit, Status = SharedOrderStatus.Filled, AveragePrice = 50000m });

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            var evt = published!.Data.Single();
            Assert.That(evt.Type, Is.EqualTo(MasterEventType.EntryFilled));
            Assert.That(evt.ExchangeOrderId, Is.EqualTo("master-order-1"));
        }

        [Test]
        public async Task ReconcileAllAsync_MasterEntryOrderGoneAndCancelled_PublishesSyntheticEntryOrderCancelled()
        {
            using var fixture = new Fixture();
            int linkId;
            using (var db = fixture.CreateDbContext())
            {
                (_, linkId, _) = await SeedGroupWithLinkAsync(db);
                db.CopyTrades.Add(PendingEntryOrderTrade(linkId, "master-order-1", "child-order-1", masterEntryPrice: 50000m, masterQty: 1m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.Orders.Add(new FakeOrder { OrderId = "master-order-1", BaseAsset = "BTC", QuoteAsset = "USDT", Quantity = 1m, Price = 50000m, Type = SharedOrderType.Limit, Status = SharedOrderStatus.Canceled });

            await fixture.Service.ReconcileAllAsync(CancellationToken.None);

            Assert.That(fixture.Channel.Reader.TryRead(out var published), Is.True);
            Assert.That(published!.Data.Single().Type, Is.EqualTo(MasterEventType.EntryOrderCancelled));
        }
    }
}
