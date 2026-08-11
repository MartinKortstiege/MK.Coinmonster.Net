using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    /// <summary>
    /// Regression coverage for the Short-side sign bug found while building the performance dashboard:
    /// CopyTradeExecutor.HandleExitFilledAsync's RealizedPnl calculation used to have no direction
    /// correction, so a profitable Short close came out negative. This is now a persisted, user-facing
    /// dashboard number (CopyTrade.RealizedPnl), so both directions get explicit coverage.
    /// </summary>
    public class RealizedPnlTests
    {
        private static async Task<(int GroupId, int LinkId)> SeedGroupWithLinkAsync(TrackerContext db, int userId)
        {
            var master = new UserApiKey { UserId = userId, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = userId, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = userId, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1.0m, Enabled = true };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id);
        }

        private static CopyTradeExecutor BuildExecutor(TrackerContext db, FakeExchangeState state)
        {
            var configuration = new ConfigurationBuilder().Build();
            var accountResolver = new AccountResolver(db);
            var copyJournal = new CopyJournal(db);
            var clientFactory = new FakeChildTradingClientFactory(state);
            var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
            return new CopyTradeExecutor(db, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance, new PositionCloseNotifier(db, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance));
        }

        [Test]
        public async Task HandleExitFilledAsync_ClosingLongAtHigherPrice_PositiveRealizedPnl()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var trade = new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = "m1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy, // opened Long
                MasterQty = 1m,
                MasterEntryPrice = 50000m,
                ChildQty = 1m,
                ChildEntryPrice = 50000m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            };
            db.CopyTrades.Add(trade);
            await db.SaveChangesAsync();

            var executor = BuildExecutor(db, new FakeExchangeState());
            await executor.HandleExitFilledAsync(groupId, linkId, new MasterEvent
            {
                GroupId = groupId,
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Type = MasterEventType.ExitFilled,
                Qty = 1m,
                Price = 55000m, // exits at a higher price - a Long should profit
                PositionSide = SharedPositionSide.Long
            }, CancellationToken.None);

            var updated = await db.CopyTrades.SingleAsync(x => x.Id == trade.Id);
            Assert.That(updated.Status, Is.EqualTo(CopyTradeStatus.Closed));
            Assert.That(updated.RealizedPnl, Is.EqualTo(5000m)); // (55000 - 50000) * 1
        }

        [Test]
        public async Task HandleExitFilledAsync_ClosingShortAtLowerPrice_PositiveRealizedPnl()
        {
            // Regression: a Short profits when price FALLS - the pre-fix formula (no direction correction)
            // came out negative here.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var trade = new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = "m1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Sell, // opened Short
                MasterQty = 1m,
                MasterEntryPrice = 50000m,
                ChildQty = 1m,
                ChildEntryPrice = 50000m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            };
            db.CopyTrades.Add(trade);
            await db.SaveChangesAsync();

            var executor = BuildExecutor(db, new FakeExchangeState());
            await executor.HandleExitFilledAsync(groupId, linkId, new MasterEvent
            {
                GroupId = groupId,
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Type = MasterEventType.ExitFilled,
                Qty = 1m,
                Price = 45000m, // exits at a lower price - a Short should profit
                PositionSide = SharedPositionSide.Short
            }, CancellationToken.None);

            var updated = await db.CopyTrades.SingleAsync(x => x.Id == trade.Id);
            Assert.That(updated.Status, Is.EqualTo(CopyTradeStatus.Closed));
            Assert.That(updated.RealizedPnl, Is.EqualTo(5000m), "a profitable Short close must be positive, not the pre-fix inverted-sign negative");
        }

        [Test]
        public async Task HandleExitFilledAsync_PartialClose_AccumulatesRealizedPnlAcrossMultipleCloses()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var trade = new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = "m1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 2m,
                MasterEntryPrice = 50000m,
                ChildQty = 2m,
                ChildEntryPrice = 50000m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            };
            db.CopyTrades.Add(trade);
            await db.SaveChangesAsync();

            var executor = BuildExecutor(db, new FakeExchangeState());

            await executor.HandleExitFilledAsync(groupId, linkId, new MasterEvent
            {
                GroupId = groupId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT",
                Type = MasterEventType.ExitFilled, Qty = 1m, Price = 51000m, PositionSide = SharedPositionSide.Long
            }, CancellationToken.None);

            var afterPartial = await db.CopyTrades.SingleAsync(x => x.Id == trade.Id);
            Assert.That(afterPartial.Status, Is.EqualTo(CopyTradeStatus.Copied));
            Assert.That(afterPartial.RealizedPnl, Is.EqualTo(1000m)); // (51000 - 50000) * 1

            await executor.HandleExitFilledAsync(groupId, linkId, new MasterEvent
            {
                GroupId = groupId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT",
                Type = MasterEventType.ExitFilled, Qty = 1m, Price = 53000m, PositionSide = SharedPositionSide.Long
            }, CancellationToken.None);

            var afterFull = await db.CopyTrades.SingleAsync(x => x.Id == trade.Id);
            Assert.That(afterFull.Status, Is.EqualTo(CopyTradeStatus.Closed));
            Assert.That(afterFull.RealizedPnl, Is.EqualTo(4000m), "must accumulate across both partial closes: 1000 + 3000"); // (51000-50000)*1 + (53000-50000)*1
        }
    }
}
