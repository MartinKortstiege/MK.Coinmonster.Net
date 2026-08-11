using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    /// <summary>
    /// Covers the new Copytrading child dashboard: CopyController.GetChildBalanceAsync/GetChildCalendarAsync/
    /// GetChildPnlBySymbolAsync, plus a regression check that GetPerformanceAsync/GetPerformanceChartAsync's
    /// new optional childAccountId scoping doesn't change their existing group-wide behavior when omitted
    /// (CopyGroupStatsCard/the overview page both call these without it).
    /// </summary>
    public class ChildDashboardTests
    {
        private static (CopyController Controller, FakeExchangeState State) CreateController(TrackerContext dbContext, int userId)
        {
            var configuration = new ConfigurationBuilder().Build();
            var accountResolver = new AccountResolver(dbContext);
            var copyJournal = new CopyJournal(dbContext);
            var state = new FakeExchangeState();
            var clientFactory = new FakeChildTradingClientFactory(state);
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
            return (controller, state);
        }

        private static async Task<(CopyGroup Group, CopyLink Link, int ChildAccountId)> SeedGroupWithLinkAsync(TrackerContext db, int userId, decimal factor = 1.0m)
        {
            var master = new UserApiKey { UserId = userId, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = userId, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = userId, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow.AddDays(-30), UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = factor, Enabled = true };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group, link, child.Id);
        }

        private static CopyTrade ClosedChild(int linkId, string symbol, decimal realizedPnl, DateTime lastRealizedAt, string masterOrderId)
            => new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = masterOrderId,
                Symbol = symbol,
                BaseAsset = symbol.Replace("USDT", ""),
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 1m,
                MasterEntryPrice = 1m,
                ChildQty = 1m,
                ChildEntryPrice = 1m,
                Status = CopyTradeStatus.Closed,
                RealizedPnl = realizedPnl,
                LastRealizedAt = lastRealizedAt,
                CreatedAt = lastRealizedAt.AddMinutes(-30),
                ClosedAt = lastRealizedAt
            };

        // --- child-balance ---------------------------------------------------------------------------------

        [Test]
        public async Task GetChildBalanceAsync_HappyPath_ReturnsBalanceAndActivatedCoinsFromPositions()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);
            var (controller, state) = CreateController(db, userId: 1);

            state.BalanceSummaryByAccountId[childAccountId] = new ChildAccountBalanceSummary(985.64m, 1126.42m, 474.4m, -140.78m);
            state.PositionsFor(childAccountId).AddRange(new[]
            {
                new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { UnrealizedPnl = -50m },
                new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "ETH", "USDT"), "ETHUSDT", 2m, DateTime.UtcNow) { UnrealizedPnl = -90.78m },
                new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "SOL", "USDT"), "SOLUSDT", 0m, DateTime.UtcNow) // flat - must not count as activated
            });

            var result = await controller.GetChildBalanceAsync(group.Id, childAccountId);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Available, Is.True);
            Assert.That(result.Data!.Equity, Is.EqualTo(985.64m));
            Assert.That(result.Data!.WalletBalance, Is.EqualTo(1126.42m));
            Assert.That(result.Data!.AvailableMargin, Is.EqualTo(474.4m));
            Assert.That(result.Data!.UnrealizedPnl, Is.EqualTo(-140.78m));
            Assert.That(result.Data!.ActivatedCoins, Is.EqualTo(2));
        }

        [Test]
        public async Task GetChildBalanceAsync_BalanceCallFails_ReturnsAvailableFalseNotAnError()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);
            var (controller, _) = CreateController(db, userId: 1);
            // No BalanceSummaryByAccountId entry seeded - FakeChildTradingClient returns null, mirroring a
            // real Bybit-call failure.

            var result = await controller.GetChildBalanceAsync(group.Id, childAccountId);

            Assert.That(result.Success, Is.True, "a failed exchange call is a valid, reportable result - not an API error");
            Assert.That(result.Data!.Available, Is.False);
            Assert.That(result.Data!.Equity, Is.Null);
        }

        // --- child-calendar ----------------------------------------------------------------------------------

        [Test]
        public async Task GetChildCalendarAsync_TradesWithinMonth_GroupedByDaySummedAndOutsideMonthExcluded()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var inMonth = new DateTime(2026, 8, 2, 10, 0, 0, DateTimeKind.Utc);
            db.CopyTrades.AddRange(
                ClosedChild(link.Id, "BTCUSDT", 22.14m, inMonth, "m1"),
                ClosedChild(link.Id, "ETHUSDT", 5m, inMonth.AddHours(3), "m2"), // same day - must be summed
                ClosedChild(link.Id, "SOLUSDT", 999m, new DateTime(2026, 7, 31, 10, 0, 0, DateTimeKind.Utc), "m3") // previous month - excluded
            );
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetChildCalendarAsync(group.Id, childAccountId, year: 2026, month: 8);

            Assert.That(result.Success, Is.True);
            var days = result.Data!.ToList();
            Assert.That(days, Has.Count.EqualTo(1));
            Assert.That(days[0].Date, Is.EqualTo(inMonth.Date));
            Assert.That(days[0].RealizedPnl, Is.EqualTo(27.14m));
        }

        // --- child-pnl-by-symbol -------------------------------------------------------------------------------

        [Test]
        public async Task GetChildPnlBySymbolAsync_TwoSymbols_SummedPerSymbolAndOrderedByMagnitude()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var today = DateTime.UtcNow;
            db.CopyTrades.AddRange(
                ClosedChild(link.Id, "AAVEUSDT", 5m, today, "m1"),
                ClosedChild(link.Id, "AAVEUSDT", 6.139m, today, "m2"),
                ClosedChild(link.Id, "DOTUSDT", 22.6388m, today, "m3")
            );
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetChildPnlBySymbolAsync(group.Id, childAccountId, period: "all");

            Assert.That(result.Success, Is.True);
            var rows = result.Data!.ToList();
            Assert.That(rows, Has.Count.EqualTo(2));
            Assert.That(rows[0].Symbol, Is.EqualTo("DOTUSDT"), "largest absolute PnL first");
            Assert.That(rows[0].RealizedPnl, Is.EqualTo(22.6388m));
            Assert.That(rows[1].Symbol, Is.EqualTo("AAVEUSDT"));
            Assert.That(rows[1].RealizedPnl, Is.EqualTo(11.139m));
        }

        [Test]
        public async Task GetChildPnlBySymbolAsync_PeriodOneDay_ExcludesOlderTrades()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            db.CopyTrades.AddRange(
                ClosedChild(link.Id, "BTCUSDT", 10m, DateTime.UtcNow, "m1"),
                ClosedChild(link.Id, "ETHUSDT", 20m, DateTime.UtcNow.AddDays(-5), "m2")
            );
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetChildPnlBySymbolAsync(group.Id, childAccountId, period: "1d");

            var rows = result.Data!.ToList();
            Assert.That(rows, Has.Count.EqualTo(1));
            Assert.That(rows[0].Symbol, Is.EqualTo("BTCUSDT"));
        }

        // --- childAccountId scoping regression on the existing performance endpoints --------------------------

        [Test]
        public async Task GetPerformanceAsync_TwoLinksInGroup_WithoutChildAccountIdReturnsCombinedTotal_WithItReturnsOnlyThatLink()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link1, childAccountId1) = await SeedGroupWithLinkAsync(db, userId: 1);
            var child2 = new UserApiKey { UserId = 1, Name = "Child2", Exchange = "Bybit", Key = "ck2", Secret = "cs2" };
            db.UserApiKeys.Add(child2);
            await db.SaveChangesAsync();
            var link2 = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child2.Id, Factor = 1.0m, Enabled = true };
            db.CopyLinks.Add(link2);
            await db.SaveChangesAsync();

            db.CopyTrades.AddRange(
                ClosedChild(link1.Id, "BTCUSDT", 100m, DateTime.UtcNow, "m1"),
                ClosedChild(link2.Id, "BTCUSDT", 50m, DateTime.UtcNow, "m2")
            );
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);

            var combined = await controller.GetPerformanceAsync(group.Id);
            Assert.That(combined.Data!.ChildSinceStartAbs, Is.EqualTo(150m), "no childAccountId - must stay group-wide for CopyGroupStatsCard/the overview page");

            var scoped = await controller.GetPerformanceAsync(group.Id, childAccountId: childAccountId1);
            Assert.That(scoped.Data!.ChildSinceStartAbs, Is.EqualTo(100m), "childAccountId given - only that link's trades");
        }

        [Test]
        public async Task GetPerformanceChartAsync_TwoLinksInGroup_WithChildAccountIdOnlyThatLinksCloses()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, link1, childAccountId1) = await SeedGroupWithLinkAsync(db, userId: 1);
            var child2 = new UserApiKey { UserId = 1, Name = "Child2", Exchange = "Bybit", Key = "ck2", Secret = "cs2" };
            db.UserApiKeys.Add(child2);
            await db.SaveChangesAsync();
            var link2 = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child2.Id, Factor = 1.0m, Enabled = true };
            db.CopyLinks.Add(link2);
            await db.SaveChangesAsync();

            var today = DateTime.UtcNow.Date;
            db.CopyTrades.AddRange(
                ClosedChild(link1.Id, "BTCUSDT", 100m, today, "m1"),
                ClosedChild(link2.Id, "BTCUSDT", 50m, today, "m2")
            );
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var scoped = await controller.GetPerformanceChartAsync(group.Id, period: "7d", childAccountId: childAccountId1);

            Assert.That(scoped.Success, Is.True);
            Assert.That(scoped.Data!.ChildCumulativeAbs[^1], Is.EqualTo(100m));
        }

        [Test]
        public async Task GetPerformanceChartAsync_NinetyDayPeriod_ReturnsNinetyDaySeries()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (group, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.GetPerformanceChartAsync(group.Id, period: "90d");

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Dates, Has.Length.EqualTo(90));
        }
    }
}
