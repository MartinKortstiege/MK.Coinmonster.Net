using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Futures;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Futures
{
    public class FuturesControllerTests
    {
        private static (FuturesController Controller, FakeExchangeState State) CreateController(TrackerContext db, int userId)
        {
            var accountResolver = new AccountResolver(db);
            var state = new FakeExchangeState();
            var clientFactory = new FakeChildTradingClientFactory(state);
            var syncService = new FuturesTradeSyncService(db, clientFactory, NullLogger<FuturesTradeSyncService>.Instance);
            var controller = new FuturesController(NullLogger<FuturesController>.Instance, db, accountResolver, clientFactory, syncService)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return (controller, state);
        }

        private static async Task<UserApiKey> SeedAccountAsync(TrackerContext db, int userId = 1)
        {
            var account = new UserApiKey { UserId = userId, Name = "MyAccount", Exchange = "Bybit", Key = "k", Secret = "s" };
            db.UserApiKeys.Add(account);
            await db.SaveChangesAsync();
            return account;
        }

        private static ClosedPnlEntry Entry(string orderId, string symbol, decimal pnl, DateTime closeTime, decimal? leverage = null)
            => new ClosedPnlEntry(orderId, symbol, SharedOrderSide.Buy, 1m, 100m, 110m, pnl, 0.1m, 0.1m, closeTime.AddMinutes(-30), closeTime, leverage);

        [Test]
        public async Task ListAccountsAsync_ReturnsOnlyThisUsersNonInvalidKeys()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            db.UserApiKeys.AddRange(
                new UserApiKey { UserId = 1, Name = "A", Exchange = "Bybit", Key = "k1", Secret = "s1" },
                new UserApiKey { UserId = 1, Name = "B", Exchange = "Bybit", Key = "k2", Secret = "s2", Invalid = true },
                new UserApiKey { UserId = 2, Name = "Other user", Exchange = "Bybit", Key = "k3", Secret = "s3" });
            await db.SaveChangesAsync();

            var (controller, _) = CreateController(db, userId: 1);
            var result = await controller.ListAccountsAsync();

            var names = result.Data!.Select(x => x.Name).ToList();
            Assert.That(names, Is.EqualTo(new[] { "A" }));
        }

        [Test]
        public async Task GetBalanceAsync_HappyPath_ReturnsBalanceAndActivatedCoins()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.BalanceSummaryByAccountId[account.Id] = new ChildAccountBalanceSummary(100m, 120m, 80m, -5m);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow));

            var result = await controller.GetBalanceAsync(account.Id);

            Assert.That(result.Data!.Available, Is.True);
            Assert.That(result.Data!.Equity, Is.EqualTo(100m));
            Assert.That(result.Data!.ActivatedCoins, Is.EqualTo(1));
        }

        [Test]
        public async Task GetPerformanceAsync_SyncsThenSumsRealizedPnlFromFuturesTrades()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.ClosedPnlByAccountId[account.Id] = new List<ClosedPnlEntry>
            {
                Entry("o1", "BTCUSDT", 10m, DateTime.UtcNow.AddDays(-5)),
                Entry("o2", "ETHUSDT", 5m, DateTime.UtcNow)
            };

            var result = await controller.GetPerformanceAsync(account.Id);

            // Gross (Bybit's own raw ClosedPnl, not netted against Open/Close fees) - confirmed live: a
            // side-by-side comparison against the account's real Bybit dashboard matched exactly on gross
            // values once same-day trades (which Bybit's own widget hadn't caught up on yet) were excluded
            // from the comparison. Netting fees was tried and reverted - it made already-correct numbers
            // wrong.
            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.SinceStartAbs, Is.EqualTo(15m));
            Assert.That(result.Data!.TodayAbs, Is.EqualTo(5m));
        }

        [Test]
        public async Task GetPerformanceAsync_LeveragedTrade_PctIsReturnOnMarginNotNotional()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            // Entry 100, Qty 1 -> Notional 100. At 10x leverage, Margin = 10. PnL 10 -> 100% ROI on margin,
            // not the 10% a notional-based calc would (wrongly) show - see Margin's own doc comment for the
            // live case (Bitget NEARUSDT 10x) this was confirmed against.
            state.ClosedPnlByAccountId[account.Id] = new List<ClosedPnlEntry> { Entry("o1", "BTCUSDT", 10m, DateTime.UtcNow, leverage: 10m) };

            var result = await controller.GetPerformanceAsync(account.Id);

            Assert.That(result.Data!.SinceStartPct, Is.EqualTo(100m));
        }

        [Test]
        public async Task GetPerformanceAsync_NoLeverageKnown_FallsBackToNotionalBasedPct()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.ClosedPnlByAccountId[account.Id] = new List<ClosedPnlEntry> { Entry("o1", "BTCUSDT", 10m, DateTime.UtcNow) }; // leverage: null

            var result = await controller.GetPerformanceAsync(account.Id);

            Assert.That(result.Data!.SinceStartPct, Is.EqualTo(10m));
        }

        [Test]
        public async Task GetPerformanceAsync_ForeignFeePct_ReducesGainsOnly_AppliedPerTradeBeforeSumming()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            account.ForeignFeePct = 20m;
            await db.SaveChangesAsync();
            var (controller, state) = CreateController(db, userId: 1);
            state.ClosedPnlByAccountId[account.Id] = new List<ClosedPnlEntry>
            {
                Entry("o1", "BTCUSDT", 100m, DateTime.UtcNow.AddDays(-5)), // gain -> reduced to 80
                Entry("o2", "ETHUSDT", -50m, DateTime.UtcNow.AddDays(-5)) // loss -> untouched
            };

            var result = await controller.GetPerformanceAsync(account.Id);

            // Per-trade-before-sum: 80 + (-50) = 30, NOT (100-50)*0.8 = 40.
            Assert.That(result.Data!.SinceStartAbs, Is.EqualTo(30m));
        }

        [Test]
        public async Task GetPnlBySymbolAsync_ForeignFeePct_ReducesGainsOnly()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            account.ForeignFeePct = 20m;
            await db.SaveChangesAsync();
            var (controller, state) = CreateController(db, userId: 1);
            state.ClosedPnlByAccountId[account.Id] = new List<ClosedPnlEntry>
            {
                Entry("o1", "BTCUSDT", 100m, DateTime.UtcNow),
                Entry("o2", "ETHUSDT", -50m, DateTime.UtcNow)
            };

            var result = await controller.GetPnlBySymbolAsync(account.Id, period: "all");

            Assert.That(result.Data!.Single(x => x.Symbol == "BTCUSDT").RealizedPnl, Is.EqualTo(80m));
            Assert.That(result.Data!.Single(x => x.Symbol == "ETHUSDT").RealizedPnl, Is.EqualTo(-50m));
        }

        [Test]
        public async Task GetPnlHistoryAsync_OnlyClosedRows_OrderHistoryAlsoIncludesOpenPosition()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.ClosedPnlByAccountId[account.Id] = new List<ClosedPnlEntry> { Entry("o1", "BTCUSDT", 10m, DateTime.UtcNow) };
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "ETH", "USDT"), "ETHUSDT", 2m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 3000m, UnrealizedPnl = 25m });

            var pnlResult = await controller.GetPnlHistoryAsync(account.Id);
            var pnlItems = pnlResult.Data!.Items.ToList();
            Assert.That(pnlItems, Has.Count.EqualTo(1));
            Assert.That(pnlItems[0].Status, Is.EqualTo(ApiFuturesTradeStatus.Closed));

            var orderHistoryResult = await controller.GetOrderHistoryAsync(account.Id);
            var orderItems = orderHistoryResult.Data!.Items.ToList();
            Assert.That(orderItems, Has.Count.EqualTo(2));
            Assert.That(orderItems.Any(x => x.Status == ApiFuturesTradeStatus.Open && x.Symbol == "ETHUSDT"), Is.True);
        }

        [Test]
        public async Task GetPnlBySymbolAsync_GroupsAndOrdersByAbsoluteMagnitude()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.ClosedPnlByAccountId[account.Id] = new List<ClosedPnlEntry>
            {
                Entry("o1", "BTCUSDT", 5m, DateTime.UtcNow),
                Entry("o2", "BTCUSDT", -20m, DateTime.UtcNow),
                Entry("o3", "ETHUSDT", 8m, DateTime.UtcNow)
            };

            var result = await controller.GetPnlBySymbolAsync(account.Id, period: "all");

            // Gross (see GetPerformanceAsync_SyncsThenSumsRealizedPnlFromFuturesTrades for why): BTCUSDT =
            // 5 + -20 = -15, ETHUSDT = 8.
            var rows = result.Data!.ToList();
            Assert.That(rows[0].Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(rows[0].RealizedPnl, Is.EqualTo(-15m));
        }

        [Test]
        public async Task ResolveAccountAsync_UnknownOrForeignApiKeyId_ReturnsError()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var otherUsersAccount = await SeedAccountAsync(db, userId: 2);
            var (controller, _) = CreateController(db, userId: 1);

            var result = await controller.GetBalanceAsync(otherUsersAccount.Id);

            Assert.That(result.Success, Is.False);
        }
    }
}
