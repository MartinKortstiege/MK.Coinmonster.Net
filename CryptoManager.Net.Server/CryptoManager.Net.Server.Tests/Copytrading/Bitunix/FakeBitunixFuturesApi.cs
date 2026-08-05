using Bitunix.Net.Enums;
using Bitunix.Net.Interfaces.Clients;
using Bitunix.Net.Objects;
using Bitunix.Net.Objects.Models;

namespace CryptoManager.Net.Server.Tests.Copytrading.Bitunix
{
    /// <summary>
    /// Hand-written fake for IBitunixRestClientFuturesApi's three sub-clients - mirrors
    /// FakeChildTradingClient's own "implement only what's exercised, throw for the rest" philosophy.
    /// Bitunix.Net's WebCallResult&lt;T&gt;/Error have public constructors (confirmed via reflection this
    /// session), so no HTTP-layer mocking is needed - results are built directly.
    /// </summary>
    public class FakeBitunixFuturesApi : IBitunixRestClientFuturesApi
    {
        public FakeBitunixFuturesApiExchangeData ExchangeDataFake { get; } = new();
        public FakeBitunixFuturesApiAccount AccountFake { get; } = new();
        public FakeBitunixFuturesApiTrading TradingFake { get; } = new();

        public IBitunixRestClientFuturesApiExchangeData ExchangeData => ExchangeDataFake;
        public IBitunixRestClientFuturesApiAccount Account => AccountFake;
        public IBitunixRestClientFuturesApiTrading Trading => TradingFake;
    }

    public class FakeBitunixFuturesApiExchangeData : IBitunixRestClientFuturesApiExchangeData
    {
        public List<BitunixContract> Contracts { get; } = new();
        public List<BitunixTicker> Tickers { get; } = new();

        public Task<WebCallResult<BitunixContract[]>> GetContractsAsync(IEnumerable<string>? symbols = null, CancellationToken ct = default)
        {
            var data = symbols == null ? Contracts.ToArray() : Contracts.Where(x => symbols.Contains(x.Symbol, StringComparer.OrdinalIgnoreCase)).ToArray();
            return Task.FromResult(new WebCallResult<BitunixContract[]>(null, data));
        }

        public Task<WebCallResult<BitunixTicker[]>> GetTickersAsync(IEnumerable<string>? symbols = null, CancellationToken ct = default)
        {
            var data = symbols == null ? Tickers.ToArray() : Tickers.Where(x => symbols.Contains(x.Symbol, StringComparer.OrdinalIgnoreCase)).ToArray();
            return Task.FromResult(new WebCallResult<BitunixTicker[]>(null, data));
        }

        public Task<WebCallResult<BitunixOrderBook>> GetOrderBookAsync(string symbol, string? limit = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<WebCallResult<BitunixKline[]>> GetKlinesAsync(string symbol, KlineInterval interval, DateTime? startTime = null, DateTime? endTime = null, int? limit = null, KlineType? klineType = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<WebCallResult<BitunixFundingRate[]>> GetFundingRateAsync(string symbol, CancellationToken ct = default) => throw new NotImplementedException();
    }

    public class FakeBitunixFuturesApiAccount : IBitunixRestClientFuturesApiAccount
    {
        public BitunixBalance? Balance { get; set; }
        public bool SetPositionModeSucceeds { get; set; } = true;
        public int SetPositionModeCallCount { get; private set; }

        public Task<WebCallResult<BitunixBalance>> GetBalancesAsync(string marginAsset, CancellationToken ct = default)
            => Task.FromResult(Balance != null
                ? new WebCallResult<BitunixBalance>(null, Balance)
                : new WebCallResult<BitunixBalance>(null, new Error(null, "No balance configured")));

        public Task<WebCallResult<BitunixPositionModeResult>> SetPositionModeAsync(PositionMode positionMode, CancellationToken ct = default)
        {
            SetPositionModeCallCount++;
            return Task.FromResult(SetPositionModeSucceeds
                ? new WebCallResult<BitunixPositionModeResult>(null, new BitunixPositionModeResult { PositionMode = positionMode })
                : new WebCallResult<BitunixPositionModeResult>(null, new Error(null, "Cannot change position mode while positions/orders are open")));
        }

        public Task<WebCallResult<BitunixLeverageMarginMode>> GetLeverageAndMarginModeAsync(string symbol, string marginAsset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<WebCallResult<BitunixLeverage>> SetLeverageAsync(string symbol, string marginAsset, int leverage, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<WebCallResult<BitunixMarginModeResult>> SetMarginModeAsync(string symbol, string marginAsset, MarginMode marginMode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<WebCallResult> AdjustPositionMarginAsync(string symbol, string marginAsset, decimal amount, PositionSide? side = null, string? positionId = null, CancellationToken ct = default) => throw new NotImplementedException();
    }

    public class FakeBitunixFuturesApiTrading : IBitunixRestClientFuturesApiTrading
    {
        public List<BitunixPosition> Positions { get; } = new();
        public List<BitunixOrder> OpenOrders { get; } = new();
        public List<BitunixOrder> OrderHistory { get; } = new();
        public List<BitunixUserTrade> UserTrades { get; } = new();
        public List<(string Symbol, OrderSide Side, OrderType OrderType, decimal Quantity, decimal? Price, bool? ReduceOnly, string? ClientOrderId)> PlacedOrders { get; } = new();
        public List<(string? OrderId, decimal? TakeProfitPrice, decimal? StopLossPrice)> ModifiedOrders { get; } = new();
        public bool PlaceOrderSucceeds { get; set; } = true;
        public bool GetOrderHistorySucceeds { get; set; } = true;
        public string NextOrderId { get; set; } = "bitunix-order-1";

        public Task<WebCallResult<BitunixOrderId>> PlaceOrderAsync(string symbol, OrderSide side, OrderType orderType, decimal quantity, decimal? price = null, TradeSide? tradeSide = null, string? positionId = null, TimeInForce? timeInForce = null, string? clientOrderId = null, bool? reduceOnly = null, decimal? takeProfitPrice = null, StopType? takeProfitStopType = null, OrderType? takeProfitOrderType = null, decimal? takeProfitOrderPrice = null, decimal? stopLossPrice = null, StopType? stopLossStopType = null, OrderType? stopLossOrderType = null, decimal? stopLossOrderPrice = null, CancellationToken ct = default)
        {
            PlacedOrders.Add((symbol, side, orderType, quantity, price, reduceOnly, clientOrderId));
            return Task.FromResult(PlaceOrderSucceeds
                ? new WebCallResult<BitunixOrderId>(null, new BitunixOrderId { OrderId = NextOrderId, ClientOrderId = clientOrderId })
                : new WebCallResult<BitunixOrderId>(null, new Error(10001, "The order amount exceeds the balance")));
        }

        public Task<WebCallResult<BitunixOrderId>> ModifyOrderAsync(string symbol, string? orderId = null, string? clientOrderId = null, decimal? quantity = null, decimal? price = null, decimal? takeProfitPrice = null, StopType? takeProfitStopType = null, OrderType? takeProfitOrderType = null, decimal? takeProfitOrderPrice = null, decimal? stopLossPrice = null, StopType? stopLossStopType = null, OrderType? stopLossOrderType = null, decimal? stopLossOrderPrice = null, CancellationToken ct = default)
        {
            ModifiedOrders.Add((orderId, takeProfitPrice, stopLossPrice));
            return Task.FromResult(new WebCallResult<BitunixOrderId>(null, new BitunixOrderId { OrderId = orderId ?? "n/a", ClientOrderId = clientOrderId }));
        }

        public Task<WebCallResult<BitunixCancelOrdersResult>> CancelOrdersAsync(string symbol, IEnumerable<BitunixCancelOrderRequest> orders, CancellationToken ct = default)
            => Task.FromResult(new WebCallResult<BitunixCancelOrdersResult>(null, new BitunixCancelOrdersResult { SuccessList = orders.Select(x => new BitunixOrderId { OrderId = x.OrderId ?? "n/a" }).ToArray() }));

        public Task<WebCallResult> CancelAllOrdersAsync(string? symbol = null, CancellationToken ct = default) => throw new NotImplementedException();

        public Task<WebCallResult<BitunixOrder>> GetOrderAsync(string? orderId = null, string? clientOrderId = null, CancellationToken ct = default)
        {
            var order = OpenOrders.Concat(OrderHistory).FirstOrDefault(x => x.OrderId == orderId || (clientOrderId != null && x.ClientOrderId == clientOrderId));
            return Task.FromResult(order != null
                ? new WebCallResult<BitunixOrder>(null, order)
                : new WebCallResult<BitunixOrder>(null, new Error(null, "Order not found")));
        }

        public Task<WebCallResult<BitunixOrderList>> GetOpenOrdersAsync(string? symbol = null, string? orderId = null, string? clientOrderId = null, OrderStatus? status = null, DateTime? startTime = null, DateTime? endTime = null, long? skip = null, long? limit = null, CancellationToken ct = default)
        {
            var data = OpenOrders.Where(x => symbol == null || x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)).ToArray();
            return Task.FromResult(new WebCallResult<BitunixOrderList>(null, new BitunixOrderList { Orders = data, Total = data.Length }));
        }

        public Task<WebCallResult<BitunixOrderList>> GetOrderHistoryAsync(string? symbol = null, string? orderId = null, string? clientOrderId = null, OrderStatus? status = null, DateTime? startTime = null, DateTime? endTime = null, long? skip = null, long? limit = null, CancellationToken ct = default)
        {
            if (!GetOrderHistorySucceeds)
                return Task.FromResult(new WebCallResult<BitunixOrderList>(null, new Error(null, "Simulated Bitunix API failure")));

            var data = OrderHistory
                .Where(x => symbol == null || x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase))
                .Where(x => status == null || x.Status == status)
                .Where(x => startTime == null || (x.UpdateTime ?? x.CreateTime) >= startTime)
                .ToArray();
            return Task.FromResult(new WebCallResult<BitunixOrderList>(null, new BitunixOrderList { Orders = data, Total = data.Length }));
        }

        public Task<WebCallResult<BitunixUserTradeList>> GetUserTradesAsync(string? symbol = null, string? orderId = null, string? positionId = null, DateTime? startTime = null, DateTime? endTime = null, long? skip = null, long? limit = null, CancellationToken ct = default)
        {
            var data = UserTrades.Where(x => orderId == null || x.OrderId == orderId).ToArray();
            return Task.FromResult(new WebCallResult<BitunixUserTradeList>(null, new BitunixUserTradeList { Trades = data, Total = data.Length }));
        }

        public Task<WebCallResult> CloseAllPositionsAsync(string? symbol = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<WebCallResult> FlashClosePositionAsync(string positionId, CancellationToken ct = default) => throw new NotImplementedException();

        public Task<WebCallResult<BitunixPosition[]>> GetPositionsAsync(string? symbol = null, string? positionId = null, long? subAccountId = null, bool? includeSubAccounts = null, CancellationToken ct = default)
        {
            var data = Positions.Where(x => symbol == null || x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)).ToArray();
            return Task.FromResult(new WebCallResult<BitunixPosition[]>(null, data));
        }

        public Task<WebCallResult<BitunixPositionHistoryList>> GetPositionHistoryAsync(string? symbol = null, string? positionId = null, DateTime? startTime = null, DateTime? endTime = null, long? skip = null, long? limit = null, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
