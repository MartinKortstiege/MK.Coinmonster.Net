using Bitunix.Net.Enums;
using Bitunix.Net.Objects.Models;
using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading.Bitunix;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading.Bitunix
{
    public class BitunixChildTradingClientTests
    {
        private static (BitunixChildTradingClient Client, FakeBitunixFuturesApi Api) CreateClient()
        {
            var api = new FakeBitunixFuturesApi();
            var client = new BitunixChildTradingClient(api, TradingMode.PerpetualLinear);
            return (client, api);
        }

        [Test]
        public async Task GetAllSymbolRulesAsync_MapsPrecisionToStep_AndMinNotionalAlwaysNull()
        {
            var (client, api) = CreateClient();
            api.ExchangeDataFake.Contracts.Add(new BitunixContract { Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", MinTradeQuantity = 0.0001m, BasePrecision = 4, SymbolStatus = SymbolStatus.Open, IsApiSupported = true });

            var rules = await client.GetAllSymbolRulesAsync(CancellationToken.None);

            var btc = rules.Single();
            Assert.That(btc.Trading, Is.True);
            Assert.That(btc.QuantityStep, Is.EqualTo(0.0001m));
            Assert.That(btc.QuantityDecimals, Is.EqualTo(4));
            Assert.That(btc.MinTradeQuantity, Is.EqualTo(0.0001m));
            // Bitunix's contracts endpoint has no min-notional field at all - always null, regardless of
            // what the contract itself reports elsewhere.
            Assert.That(btc.MinNotionalValue, Is.Null);
        }

        [Test]
        public async Task GetAllSymbolRulesAsync_NotOpenOrNotApiSupported_TradingFalse()
        {
            var (client, api) = CreateClient();
            api.ExchangeDataFake.Contracts.Add(new BitunixContract { Symbol = "XUSDT", BaseAsset = "X", QuoteAsset = "USDT", BasePrecision = 2, SymbolStatus = SymbolStatus.Stop, IsApiSupported = true });
            api.ExchangeDataFake.Contracts.Add(new BitunixContract { Symbol = "YUSDT", BaseAsset = "Y", QuoteAsset = "USDT", BasePrecision = 2, SymbolStatus = SymbolStatus.Open, IsApiSupported = false });

            var rules = await client.GetAllSymbolRulesAsync(CancellationToken.None);

            Assert.That(rules.All(x => !x.Trading), Is.True);
        }

        [Test]
        public async Task PlaceMarketOrderAsync_MapsSideAndReduceOnly()
        {
            var (client, api) = CreateClient();

            var result = await client.PlaceMarketOrderAsync("BTC", "USDT", SharedOrderSide.Sell, 1m, "CPY-00000001-E1", 50000m, reduceOnly: true, positionSide: null, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var placed = api.TradingFake.PlacedOrders.Single();
            Assert.That(placed.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(placed.Side, Is.EqualTo(OrderSide.Sell));
            Assert.That(placed.OrderType, Is.EqualTo(OrderType.Market));
            Assert.That(placed.ReduceOnly, Is.True);
            Assert.That(placed.ClientOrderId, Is.EqualTo("CPY-00000001-E1"));
        }

        [Test]
        public async Task PlaceMarketOrderAsync_ExchangeRejects_ReturnsFailureWithMessage()
        {
            var (client, api) = CreateClient();
            api.TradingFake.PlaceOrderSucceeds = false;

            var result = await client.PlaceMarketOrderAsync("BTC", "USDT", SharedOrderSide.Buy, 1m, "CPY-00000001-E1", 50000m, reduceOnly: false, positionSide: null, CancellationToken.None);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error!.Message, Does.Contain("exceeds the balance"));
        }

        [Test]
        public async Task GetPositionsAsync_MapsSideAndFiltersZeroQuantity()
        {
            var (client, api) = CreateClient();
            api.TradingFake.Positions.Add(new BitunixPosition { Symbol = "BTCUSDT", Quantity = 1.5m, Side = PositionSide.Long, AverageOpenPrice = 50000m });
            api.TradingFake.Positions.Add(new BitunixPosition { Symbol = "ETHUSDT", Quantity = 0m, Side = PositionSide.Short });

            var positions = await client.GetPositionsAsync(CancellationToken.None);

            var btc = positions.Single();
            Assert.That(btc.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(btc.PositionSide, Is.EqualTo(SharedPositionSide.Long));
            Assert.That(btc.PositionSize, Is.EqualTo(1.5m));
        }

        [Test]
        public async Task GetOrderAsync_FilledOrder_ComputesAveragePriceFromTrades()
        {
            // Regression: Bitunix's order model has no average-fill-price field at all - without deriving it
            // from GetUserTradesAsync, PollForFillAsync's fill-confirmation check (order.Status==Filled &&
            // order.AveragePrice != null) would never succeed for Bitunix.
            var (client, api) = CreateClient();
            api.TradingFake.OpenOrders.Add(new BitunixOrder { OrderId = "o1", Symbol = "BTCUSDT", Quantity = 1m, QuantityFilled = 1m, Status = OrderStatus.Filled, Side = OrderSide.Buy, OrderTypeInternal = OrderType.Market });
            api.TradingFake.UserTrades.Add(new BitunixUserTrade { OrderId = "o1", Quantity = 0.6m, Price = 50000m });
            api.TradingFake.UserTrades.Add(new BitunixUserTrade { OrderId = "o1", Quantity = 0.4m, Price = 50100m });

            var snapshot = await client.GetOrderAsync("BTC", "USDT", "o1", CancellationToken.None);

            Assert.That(snapshot, Is.Not.Null);
            Assert.That(snapshot!.Status, Is.EqualTo(SharedOrderStatus.Filled));
            // Weighted average: (0.6*50000 + 0.4*50100) / 1.0 = 50040
            Assert.That(snapshot.AveragePrice, Is.EqualTo(50040m));
        }

        [Test]
        public async Task SetPositionTpSlAsync_FindsOriginatingOpenOrder_CallsModifyOrder()
        {
            var (client, api) = CreateClient();
            api.TradingFake.OpenOrders.Add(new BitunixOrder { OrderId = "entry-1", Symbol = "BTCUSDT", Side = OrderSide.Buy, ReduceOnly = false, CreateTime = DateTime.UtcNow });

            var result = await client.SetPositionTpSlAsync("BTC", "USDT", isTakeProfit: true, 60000m, SharedPositionMode.OneWay, SharedPositionSide.Long, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var modified = api.TradingFake.ModifiedOrders.Single();
            Assert.That(modified.OrderId, Is.EqualTo("entry-1"));
            Assert.That(modified.TakeProfitPrice, Is.EqualTo(60000m));
        }

        [Test]
        public async Task SetPositionTpSlAsync_NoOriginatingOrderFound_ReturnsFailure_NeverGuesses()
        {
            var (client, _) = CreateClient();

            var result = await client.SetPositionTpSlAsync("BTC", "USDT", isTakeProfit: true, 60000m, SharedPositionMode.OneWay, SharedPositionSide.Long, CancellationToken.None);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task TrySetHedgeModeAsync_AccountHasOpenPositions_ReturnsFalse()
        {
            var (client, api) = CreateClient();
            api.AccountFake.SetPositionModeSucceeds = false;

            var result = await client.TrySetHedgeModeAsync("BTC", "USDT", CancellationToken.None);

            Assert.That(result, Is.False);
        }

        [Test]
        public async Task GetAccountBalanceSummaryAsync_ComputesEquityFromAvailableMarginAndPnl()
        {
            var (client, api) = CreateClient();
            api.AccountFake.Balance = new BitunixBalance { Available = 1000m, Margin = 200m, CrossUnrealizedPnl = 50m, IsolationUnrealizedPnl = -10m };

            var summary = await client.GetAccountBalanceSummaryAsync(CancellationToken.None);

            Assert.That(summary, Is.Not.Null);
            Assert.That(summary!.WalletBalance, Is.EqualTo(1200m));
            Assert.That(summary.UnrealizedPnl, Is.EqualTo(40m));
            Assert.That(summary.Equity, Is.EqualTo(1240m));
        }
    }
}
