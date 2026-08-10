using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class MasterTradeTrackerTests
    {
        private static async Task<CopyGroup> SeedGroupAsync(TrackerContext db, int userId)
        {
            var master = new UserApiKey { UserId = userId, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            db.UserApiKeys.Add(master);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = userId, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            return group;
        }

        private static MasterEvent EntryEvent(int groupId, string orderId, decimal qty, decimal price, SharedPositionSide side, DateTime? timestamp = null) => new()
        {
            GroupId = groupId,
            Symbol = "BTCUSDT",
            BaseAsset = "BTC",
            QuoteAsset = "USDT",
            Type = MasterEventType.EntryFilled,
            Qty = qty,
            Price = price,
            PositionSide = side,
            ExchangeOrderId = orderId,
            Timestamp = timestamp ?? DateTime.UtcNow
        };

        private static MasterEvent ExitEvent(int groupId, decimal qty, decimal price, SharedPositionSide side, DateTime? timestamp = null) => new()
        {
            GroupId = groupId,
            Symbol = "BTCUSDT",
            BaseAsset = "BTC",
            QuoteAsset = "USDT",
            Type = MasterEventType.ExitFilled,
            Qty = qty,
            Price = price,
            PositionSide = side,
            Timestamp = timestamp ?? DateTime.UtcNow
        };

        [Test]
        public async Task HandleEntryFilledAsync_NewOrder_CreatesOpenTrade()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o1", 1m, 50000m, SharedPositionSide.Long), CancellationToken.None);

            var trade = await db.MasterTrades.SingleAsync(x => x.CopyGroupId == group.Id);
            Assert.That(trade.Status, Is.EqualTo(MasterTradeStatus.Open));
            Assert.That(trade.EntryPrice, Is.EqualTo(50000m));
            Assert.That(trade.Qty, Is.EqualTo(1m));
            Assert.That(trade.Side, Is.EqualTo(SharedOrderSide.Buy));
        }

        [Test]
        public async Task HandleEntryFilledAsync_DuplicateExchangeOrderId_Ignored()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o1", 1m, 50000m, SharedPositionSide.Long), CancellationToken.None);
            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o1", 1m, 50000m, SharedPositionSide.Long), CancellationToken.None);

            var count = await db.MasterTrades.CountAsync(x => x.CopyGroupId == group.Id);
            Assert.That(count, Is.EqualTo(1), "a redelivered event for the same ExchangeOrderId must not create a second row");
        }

        [Test]
        public async Task HandleEntryFilledAsync_ReconcileAutorecoveryWithAlreadyOpenPosition_SkipsDuplicateRow()
        {
            // Regression: PositionReconciliationService.TryOpportunisticAutomaticRecoveryAsync's synthetic
            // "reconcile-autorecovery|..." entry event exists to nudge an out-of-sync Child, not to announce
            // a genuinely new Master trade - recording it as one duplicated MasterTrade rows on every Master
            // resize (confirmed live: 49 orphaned rows on CoinTech02, none with a matching CopyTrade).
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o1", 1m, 50000m, SharedPositionSide.Long), CancellationToken.None);
            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "reconcile-autorecovery|BTCUSDT|Long|1.5", 1.5m, 51000m, SharedPositionSide.Long), CancellationToken.None);

            var count = await db.MasterTrades.CountAsync(x => x.CopyGroupId == group.Id);
            Assert.That(count, Is.EqualTo(1), "a reconcile-autorecovery event for an already-open position must not create a second row");
        }

        [Test]
        public async Task HandleEntryFilledAsync_ReconcileAutorecoveryWithNoOpenPosition_StillRecordsRow()
        {
            // A position missed entirely (e.g. during an outage) has no open MasterTrade to skip against -
            // an approximate entry (live price at recovery time) is still better than never showing it.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "reconcile-autorecovery|BTCUSDT|Long|1.5", 1.5m, 51000m, SharedPositionSide.Long), CancellationToken.None);

            var count = await db.MasterTrades.CountAsync(x => x.CopyGroupId == group.Id);
            Assert.That(count, Is.EqualTo(1));
        }

        [Test]
        public async Task HandleExitFilledAsync_FullCloseLong_ComputesPositiveRealizedPnl()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o1", 1m, 50000m, SharedPositionSide.Long), CancellationToken.None);
            await tracker.HandleExitFilledAsync(group, ExitEvent(group.Id, 1m, 55000m, SharedPositionSide.Long), CancellationToken.None);

            var trade = await db.MasterTrades.SingleAsync(x => x.CopyGroupId == group.Id);
            Assert.That(trade.Status, Is.EqualTo(MasterTradeStatus.Closed));
            Assert.That(trade.RealizedPnl, Is.EqualTo(5000m));
            Assert.That(trade.ClosedAt, Is.Not.Null);
            Assert.That(trade.LastRealizedAt, Is.Not.Null);
        }

        [Test]
        public async Task HandleExitFilledAsync_FullCloseShort_ComputesPositiveRealizedPnlWhenPriceFalls()
        {
            // Same sign-correction regression as CopyTradeExecutor's Child-side fix.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o1", 1m, 50000m, SharedPositionSide.Short), CancellationToken.None);
            await tracker.HandleExitFilledAsync(group, ExitEvent(group.Id, 1m, 45000m, SharedPositionSide.Short), CancellationToken.None);

            var trade = await db.MasterTrades.SingleAsync(x => x.CopyGroupId == group.Id);
            Assert.That(trade.RealizedPnl, Is.EqualTo(5000m), "a profitable Short close must be positive");
        }

        [Test]
        public async Task HandleExitFilledAsync_PartialClose_DecrementsQtyAndStaysOpen()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o1", 2m, 50000m, SharedPositionSide.Long), CancellationToken.None);
            await tracker.HandleExitFilledAsync(group, ExitEvent(group.Id, 1m, 51000m, SharedPositionSide.Long), CancellationToken.None);

            var trade = await db.MasterTrades.SingleAsync(x => x.CopyGroupId == group.Id);
            Assert.That(trade.Status, Is.EqualTo(MasterTradeStatus.Open));
            Assert.That(trade.Qty, Is.EqualTo(1m));
            Assert.That(trade.RealizedPnl, Is.EqualTo(1000m));
            Assert.That(trade.ClosedAt, Is.Null);
        }

        [Test]
        public async Task HandleExitFilledAsync_FIFO_ClosesOldestOpenTradeFirst()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o1", 1m, 50000m, SharedPositionSide.Long, DateTime.UtcNow.AddMinutes(-10)), CancellationToken.None);
            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o2", 1m, 52000m, SharedPositionSide.Long, DateTime.UtcNow.AddMinutes(-5)), CancellationToken.None);

            // Exit only 1 unit - must close the older (o1) trade, not o2.
            await tracker.HandleExitFilledAsync(group, ExitEvent(group.Id, 1m, 53000m, SharedPositionSide.Long), CancellationToken.None);

            var o1 = await db.MasterTrades.SingleAsync(x => x.ExchangeOrderId == "o1");
            var o2 = await db.MasterTrades.SingleAsync(x => x.ExchangeOrderId == "o2");
            Assert.That(o1.Status, Is.EqualTo(MasterTradeStatus.Closed));
            Assert.That(o1.RealizedPnl, Is.EqualTo(3000m)); // (53000 - 50000) * 1
            Assert.That(o2.Status, Is.EqualTo(MasterTradeStatus.Open));
            Assert.That(o2.RealizedPnl, Is.Null);
        }

        [Test]
        public async Task HandleExitFilledAsync_ZeroPriceExit_ClosesTradeButLeavesRealizedPnlNull()
        {
            // Regression: MasterOrderClassifier.ClassifyPositionDiff's poll-based exit synthesis can fall
            // back to a literal 0 price when Bybit's position snapshot has no AverageOpenPrice at close time
            // (confirmed live on CoinTech02 - real trades netting a few dollars showed as ~-$110 to ~-$220).
            // Treating 0 as a real fill price used to fabricate a "closed for free" loss/gain; the position
            // must still close (so it doesn't leak as a stale open row), but with no fabricated PnL number.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o1", 1m, 50000m, SharedPositionSide.Long), CancellationToken.None);
            await tracker.HandleExitFilledAsync(group, ExitEvent(group.Id, 1m, 0m, SharedPositionSide.Long), CancellationToken.None);

            var trade = await db.MasterTrades.SingleAsync(x => x.CopyGroupId == group.Id);
            Assert.That(trade.Status, Is.EqualTo(MasterTradeStatus.Closed));
            Assert.That(trade.ClosedAt, Is.Not.Null);
            Assert.That(trade.RealizedPnl, Is.Null, "an unknown exit price must not be turned into a fabricated RealizedPnl");
            Assert.That(trade.ExitPrice, Is.Null, "ExitPrice is left at its unset default rather than overwritten with the bogus 0");
        }

        [Test]
        public async Task HandleExitFilledAsync_ZeroPriceThenRealPricePartialCloses_RealizedPnlReflectsOnlyTheRealSlice()
        {
            // The insidious variant found live: a trade partially closed once with the bogus 0 price (which
            // used to poison the running RealizedPnl total) and again later with a real price. The final
            // ExitPrice looks completely normal (it's just the last write), masking that the displayed total
            // included a fabricated ~-$50000 delta from the first, bogus partial close.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o1", 2m, 50000m, SharedPositionSide.Long), CancellationToken.None);
            await tracker.HandleExitFilledAsync(group, ExitEvent(group.Id, 1m, 0m, SharedPositionSide.Long), CancellationToken.None);
            await tracker.HandleExitFilledAsync(group, ExitEvent(group.Id, 1m, 55000m, SharedPositionSide.Long), CancellationToken.None);

            var trade = await db.MasterTrades.SingleAsync(x => x.CopyGroupId == group.Id);
            Assert.That(trade.Status, Is.EqualTo(MasterTradeStatus.Closed));
            Assert.That(trade.RealizedPnl, Is.EqualTo(5000m), "only the real 1-unit close at 55000 should count, not a fabricated delta from the 0-price partial");
            Assert.That(trade.ExitPrice, Is.EqualTo(55000m));
        }

        [Test]
        public async Task HandleExitFilledAsync_NoOpenTrades_NoOp()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleExitFilledAsync(group, ExitEvent(group.Id, 1m, 50000m, SharedPositionSide.Long), CancellationToken.None);

            Assert.That(await db.MasterTrades.CountAsync(), Is.EqualTo(0));
        }

        // --- FindOrCreateOpenMasterTradeIdAsync (Master<->Child row-linking, see PLAN_MasterChild_Row_Linking.md) ---

        [Test]
        public async Task FindOrCreateOpenMasterTradeIdAsync_OpenTradeAlreadyExists_ReturnsItsIdWithoutCreatingAnother()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o1", 1m, 50000m, SharedPositionSide.Long), CancellationToken.None);
            var existing = await db.MasterTrades.SingleAsync(x => x.CopyGroupId == group.Id);

            var foundId = await tracker.FindOrCreateOpenMasterTradeIdAsync(group.Id, "BTCUSDT", SharedPositionSide.Long, "BTC", "USDT", 1m, 50000m, CancellationToken.None);

            Assert.That(foundId, Is.EqualTo(existing.Id));
            Assert.That(await db.MasterTrades.CountAsync(x => x.CopyGroupId == group.Id), Is.EqualTo(1));
        }

        [Test]
        public async Task FindOrCreateOpenMasterTradeIdAsync_NothingOpenYet_CreatesAFallbackOpenRow()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            var createdId = await tracker.FindOrCreateOpenMasterTradeIdAsync(group.Id, "BTCUSDT", SharedPositionSide.Long, "BTC", "USDT", 1m, 50000m, CancellationToken.None);

            var trade = await db.MasterTrades.SingleAsync(x => x.Id == createdId);
            Assert.That(trade.Status, Is.EqualTo(MasterTradeStatus.Open));
            Assert.That(trade.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(trade.Qty, Is.EqualTo(1m));
            Assert.That(trade.EntryPrice, Is.EqualTo(50000m));
        }

        [Test]
        public async Task FindOrCreateOpenMasterTradeIdAsync_DifferentSymbol_DoesNotMatchUnrelatedOpenTrade()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await SeedGroupAsync(db, userId: 1);
            var tracker = new MasterTradeTracker(db);

            await tracker.HandleEntryFilledAsync(group, EntryEvent(group.Id, "o1", 1m, 50000m, SharedPositionSide.Long), CancellationToken.None);

            var foundId = await tracker.FindOrCreateOpenMasterTradeIdAsync(group.Id, "ETHUSDT", SharedPositionSide.Long, "ETH", "USDT", 5m, 3000m, CancellationToken.None);

            Assert.That(await db.MasterTrades.CountAsync(x => x.CopyGroupId == group.Id), Is.EqualTo(2));
            var ethTrade = await db.MasterTrades.SingleAsync(x => x.Id == foundId);
            Assert.That(ethTrade.Symbol, Is.EqualTo("ETHUSDT"));
        }
    }
}
