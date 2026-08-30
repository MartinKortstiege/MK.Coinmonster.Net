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
using Microsoft.EntityFrameworkCore;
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
            => new ClosedPnlEntry(orderId, symbol, SharedOrderSide.Buy, 1m, 100m, 110m, pnl, 0.1m, 0.1m, closeTime, leverage);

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
        public async Task GetPnlHistoryAsync_ClosedRow_CarriesLeverage()
        {
            // Regression: ApiFuturesTradeRow used to drop Leverage entirely, so the P&L tab could never show
            // it next to the position's direction the way the Copytrading positions table does.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.ClosedPnlByAccountId[account.Id] = new List<ClosedPnlEntry> { Entry("o1", "BTCUSDT", 10m, DateTime.UtcNow, leverage: 25m) };

            var result = await controller.GetPnlHistoryAsync(account.Id);

            Assert.That(result.Data!.Items.Single().Leverage, Is.EqualTo(25m));
        }

        [Test]
        public async Task GetOrderHistoryAsync_OpenPositionRow_CarriesLeverage()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "ETH", "USDT"), "ETHUSDT", 2m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 3000m, UnrealizedPnl = 25m, Leverage = 10m });

            var result = await controller.GetOrderHistoryAsync(account.Id);

            var openRow = result.Data!.Items.Single(x => x.Status == ApiFuturesTradeStatus.Open);
            Assert.That(openRow.Leverage, Is.EqualTo(10m));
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
        public async Task ClosePositionAsync_HappyPath_PlacesReduceOnlyMarketOrder()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });

            var result = await controller.ClosePositionAsync(account.Id, "BTCUSDT", SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            var order = state.Orders.Single();
            Assert.That(order.BaseAsset, Is.EqualTo("BTC"));
            Assert.That(order.Side, Is.EqualTo(SharedOrderSide.Sell), "closing a Long must sell");
        }

        [Test]
        public async Task ClosePositionAsync_NoOpenPositionForThatSide_ReturnsError()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, _) = CreateController(db, userId: 1);

            var result = await controller.ClosePositionAsync(account.Id, "BTCUSDT", SharedPositionSide.Long);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task SetPositionTpSlAsync_BothValues_SetsBothOnTheExchange()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });

            var result = await controller.SetPositionTpSlAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, tpPrice: 65000m, slPrice: 55000m);

            Assert.That(result.Success, Is.True);
            Assert.That(state.SetPositionTpSlCallCount, Is.EqualTo(2));
            var position = state.PositionsFor(account.Id).Single();
            Assert.That(position.TakeProfitPrice, Is.EqualTo(65000m));
            Assert.That(position.StopLossPrice, Is.EqualTo(55000m));
        }

        [Test]
        public async Task SetPositionTpSlAsync_NoValuesProvided_ReturnsErrorWithoutTouchingTheExchange()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);

            var result = await controller.SetPositionTpSlAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, tpPrice: null, slPrice: null);

            Assert.That(result.Success, Is.False);
            Assert.That(state.SetPositionTpSlCallCount, Is.EqualTo(0));
        }

        [Test]
        public async Task GetPositionsAsync_MapsCostAsMarginAndBreakevenForLong()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 2m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m, Leverage = 10m });

            var result = await controller.GetPositionsAsync(account.Id);

            var position = result.Data!.Single();
            Assert.That(position.Cost, Is.EqualTo(12000m), "2 * 60000 / 10 leverage = 12000 margin");
            Assert.That(position.Breakeven, Is.GreaterThan(60000m), "a Long's breakeven must sit above entry (covers the round-trip fee)");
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

        [Test]
        public async Task SetTrailingTpAsync_HappyPath_CreatesConfigRow()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 65000m, distance: 300m);

            Assert.That(result.Success, Is.True);
            var config = await db.FuturesTrailingTps.SingleAsync(x => x.UserApiKeyId == account.Id);
            Assert.That(config.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(config.PositionSide, Is.EqualTo(SharedPositionSide.Long));
            Assert.That(config.ActivationPrice, Is.EqualTo(65000m));
            Assert.That(config.TrailingDistance, Is.EqualTo(300m));
        }

        [Test]
        public async Task SetTrailingTpAsync_ExistingConfig_UpdatesInPlaceRatherThanDuplicating()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });
            await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 65000m, distance: 300m);

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 66000m, distance: 400m);

            Assert.That(result.Success, Is.True);
            Assert.That(await db.FuturesTrailingTps.CountAsync(x => x.UserApiKeyId == account.Id), Is.EqualTo(1));
            var config = await db.FuturesTrailingTps.SingleAsync(x => x.UserApiKeyId == account.Id);
            Assert.That(config.ActivationPrice, Is.EqualTo(66000m));
            Assert.That(config.TrailingDistance, Is.EqualTo(400m));
        }

        [Test]
        public async Task SetTrailingTpAsync_DistanceOmitted_RemovesExistingConfig()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });
            await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 65000m, distance: 300m);

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: null, distance: null);

            Assert.That(result.Success, Is.True);
            Assert.That(await db.FuturesTrailingTps.AnyAsync(x => x.UserApiKeyId == account.Id), Is.False);
        }

        [Test]
        public async Task SetTrailingTpAsync_DistanceZeroOrNegative_RemovesExistingConfig()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });
            await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 65000m, distance: 300m);

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 65000m, distance: 0m);

            Assert.That(result.Success, Is.True);
            Assert.That(await db.FuturesTrailingTps.AnyAsync(x => x.UserApiKeyId == account.Id), Is.False);
        }

        [Test]
        public async Task SetTrailingTpAsync_DisableWithNoExistingConfig_StillReturnsSuccess()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: null, distance: null);

            Assert.That(result.Success, Is.True);
        }

        [Test]
        public async Task SetTrailingTpAsync_DistanceProvidedButActivationPriceMissing_ReturnsError()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: null, distance: 300m);

            Assert.That(result.Success, Is.False);
            Assert.That(await db.FuturesTrailingTps.AnyAsync(x => x.UserApiKeyId == account.Id), Is.False);
        }

        [Test]
        public async Task SetTrailingTpAsync_NoOpenPositionForThatSide_ReturnsErrorWithoutCreatingConfig()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, _) = CreateController(db, userId: 1);

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 65000m, distance: 300m);

            Assert.That(result.Success, Is.False);
            Assert.That(await db.FuturesTrailingTps.AnyAsync(x => x.UserApiKeyId == account.Id), Is.False);
        }

        [Test]
        public async Task SetTrailingTpAsync_NativeCapableAccount_SetsOnExchangeImmediately()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.SupportsNativeTrailingStop = true;
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 65000m, distance: 300m);

            Assert.That(result.Success, Is.True);
            Assert.That(state.SetNativeTrailingStopCallCount, Is.EqualTo(1));
            var call = state.NativeTrailingStopCalls.Single();
            Assert.That(call.TrailingDistance, Is.EqualTo(300m));
            Assert.That(call.ActivePrice, Is.EqualTo(65000m));
            // The DB row still gets written even for a native account - purely as our own memory of the
            // activation price, since Bybit never echoes it back on read (see GetTrailingStopDistance).
            Assert.That(await db.FuturesTrailingTps.AnyAsync(x => x.UserApiKeyId == account.Id), Is.True);
        }

        [Test]
        public async Task SetTrailingTpAsync_NativeCapableAccount_DisableClearsOnExchange()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.SupportsNativeTrailingStop = true;
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });
            await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 65000m, distance: 300m);

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: null, distance: null);

            Assert.That(result.Success, Is.True);
            Assert.That(state.SetNativeTrailingStopCallCount, Is.EqualTo(2));
            var clearCall = state.NativeTrailingStopCalls[1];
            Assert.That(clearCall.TrailingDistance, Is.Null);
            Assert.That(clearCall.ActivePrice, Is.Null);
            Assert.That(await db.FuturesTrailingTps.AnyAsync(x => x.UserApiKeyId == account.Id), Is.False);
        }

        [Test]
        public async Task SetTrailingTpAsync_NativeCapableAccount_ExchangeCallFails_ReturnsErrorWithoutWritingConfig()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.SupportsNativeTrailingStop = true;
            state.NextNativeTrailingStopShouldFail = true;
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 65000m, distance: 300m);

            Assert.That(result.Success, Is.False);
            Assert.That(await db.FuturesTrailingTps.AnyAsync(x => x.UserApiKeyId == account.Id), Is.False, "a failed exchange call must not leave a config row behind implying it succeeded");
        }

        [Test]
        public async Task SetTrailingTpAsync_NativeCapableAccount_LongActivationPriceNotAboveLivePrice_ReturnsErrorWithoutCallingExchange()
        {
            // Regression for a confirmed live Bybit Demo failure (-10020): Bybit's native trading-stop
            // endpoint rejects an activePrice that isn't already strictly above BOTH the entry price and the
            // current live price for a Long - this must be caught here with a clear message instead of
            // Bybit's own raw error text leaking through.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.SupportsNativeTrailingStop = true;
            state.LastPrice = 70000m; // live price already above the activation price below
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 65000m, distance: 300m);

            Assert.That(result.Success, Is.False);
            Assert.That(state.SetNativeTrailingStopCallCount, Is.EqualTo(0), "must be rejected before ever calling the exchange");
            Assert.That(await db.FuturesTrailingTps.AnyAsync(x => x.UserApiKeyId == account.Id), Is.False);
        }

        [Test]
        public async Task SetTrailingTpAsync_NativeCapableAccount_ShortActivationPriceNotBelowLivePrice_ReturnsErrorWithoutCallingExchange()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.SupportsNativeTrailingStop = true;
            state.LastPrice = 55000m; // live price already below the activation price below
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Short, AverageOpenPrice = 60000m });

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Short, activationPrice: 58000m, distance: 300m);

            Assert.That(result.Success, Is.False);
            Assert.That(state.SetNativeTrailingStopCallCount, Is.EqualTo(0));
            Assert.That(await db.FuturesTrailingTps.AnyAsync(x => x.UserApiKeyId == account.Id), Is.False);
        }

        [Test]
        public async Task SetTrailingTpAsync_NativeCapableAccount_ActivationPriceBeyondLivePrice_Succeeds()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.SupportsNativeTrailingStop = true;
            state.LastPrice = 62000m; // activation (65000) is above both entry (60000) and live (62000)
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });

            var result = await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 65000m, distance: 300m);

            Assert.That(result.Success, Is.True);
            Assert.That(state.SetNativeTrailingStopCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task GetPositionsAsync_ConfiguredTrailingTp_ReturnsActivationPriceAndDistanceOnTheMatchingPosition()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });
            await controller.SetTrailingTpAsync(account.Id, "BTCUSDT", SharedPositionSide.Long, activationPrice: 65000m, distance: 300m);

            var result = await controller.GetPositionsAsync(account.Id);

            var position = result.Data!.Single();
            Assert.That(position.TrailingTpActivationPrice, Is.EqualTo(65000m));
            Assert.That(position.TrailingTpDistance, Is.EqualTo(300m));
        }

        [Test]
        public async Task GetPositionsAsync_LiveExchangeTrailingStopDistance_PreferredOverDbConfig()
        {
            // Mirrors SdkChildTradingClient's own BybitSharedPosition subclass - BalancesController.
            // GetTrailingStopDistance finds it via the position's own runtime type, same reflection
            // convention as GetRealizedPnl. Simulates a trailing stop set directly on the exchange, bypassing
            // this app's dialog entirely - no FuturesTrailingTp DB row exists for it at all.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            var position = new PositionWithTrailingStopDistance(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow)
            {
                PositionSide = SharedPositionSide.Long,
                AverageOpenPrice = 60000m,
                TrailingStopDistance = 500m
            };
            state.PositionsFor(account.Id).Add(position);

            var result = await controller.GetPositionsAsync(account.Id);

            var row = result.Data!.Single();
            Assert.That(row.TrailingTpDistance, Is.EqualTo(500m));
            Assert.That(row.TrailingTpActivationPrice, Is.Null, "Bybit never echoes the active price back on read - unknown since we never set it ourselves");
        }

        private sealed record PositionWithTrailingStopDistance(SharedSymbol? SharedSymbolValue, string SymbolValue, decimal PositionSizeValue, DateTime? UpdateTimeValue)
            : SharedPosition(SharedSymbolValue, SymbolValue, PositionSizeValue, UpdateTimeValue)
        {
            public decimal? TrailingStopDistance { get; set; }
        }

        [Test]
        public async Task GetPricesAsync_ReturnsPricesOnlyForOpenPositionSymbols()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, state) = CreateController(db, userId: 1);
            state.PositionsFor(account.Id).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 60000m });
            state.PricesBySymbol["BTCUSDT"] = 61234.5m;
            state.PricesBySymbol["ETHUSDT"] = 3000m; // no open position for this symbol - must not be returned

            var result = await controller.GetPricesAsync(account.Id);

            Assert.That(result.Data, Has.Count.EqualTo(1));
            Assert.That(result.Data!["BTCUSDT"], Is.EqualTo(61234.5m));
        }

        [Test]
        public async Task GetPricesAsync_NoOpenPositions_ReturnsEmpty()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var (controller, _) = CreateController(db, userId: 1);

            var result = await controller.GetPricesAsync(account.Id);

            Assert.That(result.Data, Is.Empty);
        }
    }
}
