using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class CopyGroupPerformanceTests
    {
        private static CopyController CreateController(TrackerContext dbContext, int userId)
        {
            var configuration = new ConfigurationBuilder().Build();
            var accountResolver = new AccountResolver(dbContext);
            var copyJournal = new CopyJournal(dbContext);
            var clientFactory = new FakeChildTradingClientFactory(new FakeExchangeState());
            var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
            var executor = new CopyTradeExecutor(dbContext, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance, new PositionCloseNotifier(dbContext, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance));
            var controller = new CopyController(
                NullLogger<CopyController>.Instance,
                dbContext,
                accountResolver,
                copyJournal,
                clientFactory,
                new FakeCopyFeeHistoryClient(),
                volumeCalculator,
                new FakeReconciliationTrigger(),
                executor)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return controller;
        }

        private static async Task<(CopyGroup Group, CopyLink Link)> SeedGroupWithLinkAsync(TrackerContext db, int userId, DateTime? createdAt = null)
        {
            var master = new UserApiKey { UserId = userId, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = userId, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = userId, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = createdAt ?? DateTime.UtcNow.AddDays(-10), UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1.0m, Enabled = true };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group, link);
        }

        [Test]
        public async Task GetPerformanceAsync_SumsChildRealizedPnlSinceStartAndToday()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link) = await SeedGroupWithLinkAsync(db, userId: 1);

            db.CopyTrades.AddRange(
                new CopyTrade { CopyLinkId = link.Id, MasterOrderId = "m1", Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Side = SharedOrderSide.Buy, MasterQty = 1m, MasterEntryPrice = 1m, ChildQty = 1m, ChildEntryPrice = 50000m, Status = CopyTradeStatus.Closed, RealizedPnl = 500m, LastRealizedAt = DateTime.UtcNow.AddDays(-5), CreatedAt = DateTime.UtcNow.AddDays(-5) },
                new CopyTrade { CopyLinkId = link.Id, MasterOrderId = "m2", Symbol = "ETHUSDT", BaseAsset = "ETH", QuoteAsset = "USDT", Side = SharedOrderSide.Buy, MasterQty = 1m, MasterEntryPrice = 1m, ChildQty = 1m, ChildEntryPrice = 3000m, Status = CopyTradeStatus.Closed, RealizedPnl = 100m, LastRealizedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow },
                new CopyTrade { CopyLinkId = link.Id, MasterOrderId = "m3", Symbol = "SOLUSDT", BaseAsset = "SOL", QuoteAsset = "USDT", Side = SharedOrderSide.Sell, MasterQty = 1m, MasterEntryPrice = 1m, ChildQty = 1m, ChildEntryPrice = 100m, Status = CopyTradeStatus.Copied, RealizedPnl = null, CreatedAt = DateTime.UtcNow } // still fully open, no realization yet - must not count
            );
            await db.SaveChangesAsync();

            var controller = CreateController(db, userId: 1);
            var result = await controller.GetPerformanceAsync(group.Id);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.ChildSinceStartAbs, Is.EqualTo(600m));
            Assert.That(result.Data!.ChildTodayAbs, Is.EqualTo(100m));
            Assert.That(result.Data!.ChildSinceStartPct, Is.Not.Null);
        }

        [Test]
        public async Task GetPerformanceAsync_PctNullWhenNotionalZero()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            var controller = CreateController(db, userId: 1);
            var result = await controller.GetPerformanceAsync(group.Id);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.ChildSinceStartAbs, Is.EqualTo(0m));
            Assert.That(result.Data!.ChildSinceStartPct, Is.Null, "no closed trades - notional is zero, must not show a misleading 0%");
        }

        [Test]
        public async Task GetPerformanceAsync_SumsMasterFromMasterTrades()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            db.MasterTrades.Add(new MasterTrade
            {
                CopyGroupId = group.Id,
                ExchangeOrderId = "mo1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                PositionSide = SharedPositionSide.Long,
                Qty = 1m,
                EntryPrice = 50000m,
                ExitPrice = 51000m,
                RealizedPnl = 1000m,
                LastRealizedAt = DateTime.UtcNow,
                Status = MasterTradeStatus.Closed,
                CreatedAt = DateTime.UtcNow.AddDays(-1),
                ClosedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            var controller = CreateController(db, userId: 1);
            var result = await controller.GetPerformanceAsync(group.Id);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.MasterSinceStartAbs, Is.EqualTo(1000m));
            Assert.That(result.Data!.MasterTodayAbs, Is.EqualTo(1000m));
        }

        [Test]
        public async Task GetPerformanceAsync_MasterForeignFeePct_ReducesGainsOnly_ChildUnaffected()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link) = await SeedGroupWithLinkAsync(db, userId: 1);
            (await db.UserApiKeys.FindAsync(group.MasterAccountId))!.ForeignFeePct = 20m;

            db.MasterTrades.AddRange(
                new MasterTrade { CopyGroupId = group.Id, ExchangeOrderId = "mo1", Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Side = SharedOrderSide.Buy, PositionSide = SharedPositionSide.Long, Qty = 1m, EntryPrice = 50000m, ExitPrice = 51000m, RealizedPnl = 1000m, LastRealizedAt = DateTime.UtcNow, Status = MasterTradeStatus.Closed, CreatedAt = DateTime.UtcNow.AddDays(-1), ClosedAt = DateTime.UtcNow },
                new MasterTrade { CopyGroupId = group.Id, ExchangeOrderId = "mo2", Symbol = "ETHUSDT", BaseAsset = "ETH", QuoteAsset = "USDT", Side = SharedOrderSide.Sell, PositionSide = SharedPositionSide.Short, Qty = 1m, EntryPrice = 3000m, ExitPrice = 3500m, RealizedPnl = -500m, LastRealizedAt = DateTime.UtcNow, Status = MasterTradeStatus.Closed, CreatedAt = DateTime.UtcNow.AddDays(-1), ClosedAt = DateTime.UtcNow });
            db.CopyTrades.Add(new CopyTrade { CopyLinkId = link.Id, MasterOrderId = "mo1", Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Side = SharedOrderSide.Buy, MasterQty = 1m, MasterEntryPrice = 1m, ChildQty = 1m, ChildEntryPrice = 50000m, Status = CopyTradeStatus.Closed, RealizedPnl = 1000m, LastRealizedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var controller = CreateController(db, userId: 1);
            var result = await controller.GetPerformanceAsync(group.Id);

            // Per-trade-before-sum: (1000 * 0.8) + (-500) = 300, NOT (1000-500)*0.8 = 400.
            Assert.That(result.Data!.MasterSinceStartAbs, Is.EqualTo(300m));
            Assert.That(result.Data!.ChildSinceStartAbs, Is.EqualTo(1000m), "Child has no fee configured - must stay untouched");
        }

        [Test]
        public async Task GetPerformanceAsync_ChildForeignFeePct_ReducesGainsOnly_MasterUnaffected()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link) = await SeedGroupWithLinkAsync(db, userId: 1);
            (await db.UserApiKeys.FindAsync(link.ChildAccountId))!.ForeignFeePct = 25m;

            db.CopyTrades.AddRange(
                new CopyTrade { CopyLinkId = link.Id, MasterOrderId = "m1", Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Side = SharedOrderSide.Buy, MasterQty = 1m, MasterEntryPrice = 1m, ChildQty = 1m, ChildEntryPrice = 50000m, Status = CopyTradeStatus.Closed, RealizedPnl = 400m, LastRealizedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow },
                new CopyTrade { CopyLinkId = link.Id, MasterOrderId = "m2", Symbol = "ETHUSDT", BaseAsset = "ETH", QuoteAsset = "USDT", Side = SharedOrderSide.Sell, MasterQty = 1m, MasterEntryPrice = 1m, ChildQty = 1m, ChildEntryPrice = 3000m, Status = CopyTradeStatus.Closed, RealizedPnl = -100m, LastRealizedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var controller = CreateController(db, userId: 1);
            var result = await controller.GetPerformanceAsync(group.Id, childAccountId: link.ChildAccountId);

            // 400 * 0.75 + (-100) = 200
            Assert.That(result.Data!.ChildSinceStartAbs, Is.EqualTo(200m));
        }

        [Test]
        public async Task GetPerformanceChartAsync_SevenDay_ReturnsCumulativeGapFilledSeries()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link) = await SeedGroupWithLinkAsync(db, userId: 1, createdAt: DateTime.UtcNow.AddDays(-30));

            var today = DateTime.UtcNow.Date;
            db.CopyTrades.AddRange(
                new CopyTrade { CopyLinkId = link.Id, MasterOrderId = "m1", Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Side = SharedOrderSide.Buy, MasterQty = 1m, MasterEntryPrice = 1m, ChildQty = 1m, ChildEntryPrice = 1m, Status = CopyTradeStatus.Closed, RealizedPnl = 100m, LastRealizedAt = today.AddDays(-5), CreatedAt = today.AddDays(-5) },
                new CopyTrade { CopyLinkId = link.Id, MasterOrderId = "m2", Symbol = "ETHUSDT", BaseAsset = "ETH", QuoteAsset = "USDT", Side = SharedOrderSide.Buy, MasterQty = 1m, MasterEntryPrice = 1m, ChildQty = 1m, ChildEntryPrice = 1m, Status = CopyTradeStatus.Closed, RealizedPnl = 50m, LastRealizedAt = today.AddDays(-2), CreatedAt = today.AddDays(-2) }
            );
            await db.SaveChangesAsync();

            var controller = CreateController(db, userId: 1);
            var result = await controller.GetPerformanceChartAsync(group.Id, period: "7d");

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Dates, Has.Length.EqualTo(7));
            Assert.That(result.Data!.Dates[0], Is.EqualTo(today.AddDays(-6)));
            Assert.That(result.Data!.Dates[^1], Is.EqualTo(today));
            // Day -5: jumps to 100 and stays flat until day -2 (jumps to 150), then flat through today.
            var dayMinus5Index = Array.IndexOf(result.Data!.Dates, today.AddDays(-5));
            var dayMinus3Index = Array.IndexOf(result.Data!.Dates, today.AddDays(-3));
            var dayMinus2Index = Array.IndexOf(result.Data!.Dates, today.AddDays(-2));
            Assert.That(result.Data!.ChildCumulativeAbs[dayMinus5Index], Is.EqualTo(100m));
            Assert.That(result.Data!.ChildCumulativeAbs[dayMinus3Index], Is.EqualTo(100m), "no close that day - must repeat the prior cumulative value, not reset to 0");
            Assert.That(result.Data!.ChildCumulativeAbs[dayMinus2Index], Is.EqualTo(150m));
            Assert.That(result.Data!.ChildCumulativeAbs[^1], Is.EqualTo(150m));
        }

        [Test]
        public async Task GetPerformanceChartAsync_Month_RequiresYearAndMonth()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            var controller = CreateController(db, userId: 1);
            var result = await controller.GetPerformanceChartAsync(group.Id, period: "month");

            Assert.That(result.Success, Is.False);
        }
    }
}
