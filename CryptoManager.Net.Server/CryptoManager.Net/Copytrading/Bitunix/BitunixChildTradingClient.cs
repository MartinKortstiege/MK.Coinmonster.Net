using Bitunix.Net;
using Bitunix.Net.Clients;
using Bitunix.Net.Enums;
using Bitunix.Net.Interfaces.Clients;
using Bitunix.Net.Objects.Models;
using CryptoClients.Net.Models;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;
using BitunixError = Bitunix.Net.Objects.Error;

namespace CryptoManager.Net.Copytrading.Bitunix
{
    public class BitunixChildTradingClientFactory : IChildTradingClientFactory
    {
        // applySymbolMapping is handled by the wrapping MappingAwareChildTradingClientFactory - this raw
        // per-exchange factory always returns the unwrapped client, same as before this parameter existed.
        public IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode, bool applySymbolMapping = false)
        {
            var client = new BitunixRestClient(options =>
            {
                options.ApiCredentials = new BitunixApiCredentials(childAccount.Key, childAccount.Secret);
                options.Environment = BitunixEnvironment.Live;
            });
            return new BitunixChildTradingClient(client.FuturesApi, tradingMode);
        }
    }

    /// <summary>
    /// IChildTradingClient for Bitunix - fully native (Bitunix.Net implements none of
    /// CryptoExchange.Net.SharedApis, confirmed via grep across the whole package - there is no generic
    /// _client.GetPositionsAsync("Bitunix", ...) path available the way there is for Bybit/Bitget). Every
    /// method here is written directly against IBitunixRestClientFuturesApi.{ExchangeData,Account,Trading} -
    /// same shape as BalancesController's own existing Bitunix handling, just extended to the full
    /// Copytrading surface. Takes the interface (not the concrete BitunixRestClient) so tests can substitute a
    /// hand-written fake, matching this codebase's own IChildTradingClient/FakeChildTradingClient philosophy -
    /// the factory owns the one real BitunixRestClient construction, cheap enough per-account that no shared/
    /// cached IExchangeRestClient equivalent is needed (there's no IExchangeUserClientProvider entry for an
    /// exchange outside CryptoClients.Net's own registry anyway).
    ///
    /// Futures-only (matches the user's own request and every other exchange's Copytrading scope in this
    /// codebase so far) - Spot methods are never called for a Bitunix link since MasterTradingMode never
    /// resolves to Spot for this exchange in practice, but nothing here assumes that; TradingMode is still
    /// threaded through unused today, mirroring SdkChildTradingClient's own shape.
    /// </summary>
    public class BitunixChildTradingClient : IChildTradingClient
    {
        private const string MarginAsset = "USDT";

        private readonly IBitunixRestClientFuturesApi _futuresApi;
        private readonly TradingMode _tradingMode;

        public BitunixChildTradingClient(IBitunixRestClientFuturesApi futuresApi, TradingMode tradingMode)
        {
            _futuresApi = futuresApi;
            _tradingMode = tradingMode;
        }

        public async Task<IReadOnlyList<SymbolRules>> GetAllSymbolRulesAsync(CancellationToken ct)
        {
            var result = await _futuresApi.ExchangeData.GetContractsAsync(ct: ct);
            if (!result.Success)
                return [];

            return result.Data.Select(x => new SymbolRules(
                x.BaseAsset,
                x.QuoteAsset,
                Trading: x.SymbolStatus == SymbolStatus.Open && x.IsApiSupported,
                MinTradeQuantity: x.MinTradeQuantity,
                // Bitunix has no min-notional concept at all on this endpoint - permanently null here.
                // VolumeCalculator.CalculateAsync's own unconditional rounded<=0 guard (added alongside this
                // implementation) is what actually protects a zero-quantity order for this exchange, not this
                // field.
                MinNotionalValue: null,
                QuantityStep: PrecisionToStep(x.BasePrecision),
                QuantityDecimals: x.BasePrecision,
                PriceStep: PrecisionToStep(x.QuotePrecision),
                PriceDecimals: x.QuotePrecision)).ToList();
        }

        // Bitunix only ever reports a digit-count precision (e.g. 4), not an explicit step size like
        // Bybit/Bitget do - derive the step ExchangeHelpers.ApplyRules expects (0.0001 for 4 digits).
        private static decimal PrecisionToStep(int decimals) => decimals <= 0 ? 1m : 1m / (decimal)Math.Pow(10, decimals);

        public async Task<HttpResult<string>> PlaceMarketOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, string clientOrderId, decimal? referencePrice, bool reduceOnly, SharedPositionSide? positionSide, CancellationToken ct, decimal? slippageTolerancePct = null)
            => await PlaceOrderInternalAsync($"{baseAsset}{quoteAsset}".ToUpperInvariant(), side, OrderType.Market, quantity, null, clientOrderId, reduceOnly, positionSide, ct);

        public async Task<HttpResult<string>> PlaceLimitOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, decimal price, string clientOrderId, SharedPositionSide? positionSide, CancellationToken ct)
            => await PlaceOrderInternalAsync($"{baseAsset}{quoteAsset}".ToUpperInvariant(), side, OrderType.Limit, quantity, price, clientOrderId, reduceOnly: false, positionSide, ct);

        private async Task<HttpResult<string>> PlaceOrderInternalAsync(string symbol, SharedOrderSide side, OrderType orderType, decimal quantity, decimal? price, string clientOrderId, bool reduceOnly, SharedPositionSide? positionSide, CancellationToken ct)
        {
            var bitunixSide = side == SharedOrderSide.Sell ? OrderSide.Sell : OrderSide.Buy;
            // TradeSide/positionId only matter in Hedge mode (per PlaceOrderAsync's own doc comment: "only
            // required in hedge mode") - null in OneWay mode is correct and matches every other IChildTradingClient
            // implementation's positionSide==null-means-OneWay convention (see the interface's own doc comment).
            TradeSide? tradeSide = positionSide != null ? (reduceOnly ? TradeSide.Close : TradeSide.Open) : null;

            var result = await _futuresApi.Trading.PlaceOrderAsync(symbol, bitunixSide, orderType, quantity,
                price: price, tradeSide: tradeSide, timeInForce: orderType == OrderType.Limit ? TimeInForce.GoodTillCanceled : null,
                clientOrderId: clientOrderId, reduceOnly: reduceOnly, ct: ct);

            return result.Success ? Success(result.Data.OrderId) : Failure(result.Error);
        }

        public async Task<ChildOrderSnapshot?> GetOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var result = await _futuresApi.Trading.GetOrderAsync(orderId: orderId, ct: ct);
            if (!result.Success)
                return null;

            return await ToSnapshotAsync(result.Data, ct);
        }

        public async Task<IReadOnlyList<ChildOrderSnapshot>> GetOpenOrdersAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var symbol = $"{baseAsset}{quoteAsset}".ToUpperInvariant();
            var result = await _futuresApi.Trading.GetOpenOrdersAsync(symbol: symbol, ct: ct);
            if (!result.Success)
                return [];

            var snapshots = new List<ChildOrderSnapshot>();
            foreach (var order in result.Data.Orders)
                snapshots.Add(await ToSnapshotAsync(order, ct));
            return snapshots;
        }

        public async Task<IReadOnlyList<ChildOrderSnapshot>> GetAllOpenOrdersAsync(CancellationToken ct)
        {
            var result = await _futuresApi.Trading.GetOpenOrdersAsync(ct: ct);
            if (!result.Success)
                return [];

            var snapshots = new List<ChildOrderSnapshot>();
            foreach (var order in result.Data.Orders)
                snapshots.Add(await ToSnapshotAsync(order, ct));
            return snapshots;
        }

        // Bitunix's order model has no average-fill-price field at all (confirmed against BitunixOrder's full
        // property list) - only the order's own target Price and the filled Quantity. A filled/partially-filled
        // order's actual fill price has to be derived from its trades. Without this, PollForFillAsync's
        // "order.Status == Filled && order.AveragePrice != null" fill-confirmation check would never succeed
        // for Bitunix, leaving every entry stuck as "still settling" forever.
        private async Task<ChildOrderSnapshot> ToSnapshotAsync(BitunixOrder order, CancellationToken ct)
        {
            decimal? averagePrice = null;
            if ((order.QuantityFilled ?? 0m) > 0m)
            {
                var trades = await _futuresApi.Trading.GetUserTradesAsync(orderId: order.OrderId, ct: ct);
                if (trades.Success && trades.Data.Trades.Length > 0)
                {
                    var totalQty = trades.Data.Trades.Sum(x => x.Quantity);
                    if (totalQty > 0m)
                        averagePrice = trades.Data.Trades.Sum(x => x.Quantity * x.Price) / totalQty;
                }
            }

            return new ChildOrderSnapshot(
                order.OrderId,
                order.ClientOrderId,
                MapStatus(order.Status),
                averagePrice,
                order.QuantityFilled,
                order.OrderType == OrderType.Market ? SharedOrderType.Market : SharedOrderType.Limit,
                order.Price,
                order.Quantity,
                new SharedSymbol(_tradingMode, SplitBase(order.Symbol), SplitQuote(order.Symbol)));
        }

        // Bitunix's order/position models only ever give a combined "BTCUSDT"-style symbol string, never
        // separate base/quote fields (unlike BitunixContract, which does) - USDT-margined-only assumption,
        // matching MarginAsset's own hardcoded "USDT" above; there is no USDC-margined Bitunix product in
        // scope here.
        private static string SplitBase(string symbol) => symbol.EndsWith(MarginAsset, StringComparison.OrdinalIgnoreCase) ? symbol[..^MarginAsset.Length] : symbol;
        private static string SplitQuote(string symbol) => symbol.EndsWith(MarginAsset, StringComparison.OrdinalIgnoreCase) ? MarginAsset : string.Empty;

        private static SharedOrderStatus MapStatus(OrderStatus? status) => status switch
        {
            OrderStatus.Filled => SharedOrderStatus.Filled,
            OrderStatus.Canceled => SharedOrderStatus.Canceled,
            _ => SharedOrderStatus.Open
        };

        public async Task<bool> CancelOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var symbol = $"{baseAsset}{quoteAsset}".ToUpperInvariant();
            var result = await _futuresApi.Trading.CancelOrdersAsync(symbol, [new BitunixCancelOrderRequest { OrderId = orderId }], ct);
            return result.Success && result.Data.SuccessList.Any(x => x.OrderId == orderId);
        }

        public async Task<IReadOnlyList<SharedPosition>> GetPositionsAsync(CancellationToken ct)
        {
            if (_tradingMode == TradingMode.Spot)
                return [];

            var result = await _futuresApi.Trading.GetPositionsAsync(ct: ct);
            if (!result.Success)
                return [];

            return result.Data.Where(x => x.Quantity != 0).Select(ToSharedPosition).ToList();
        }

        private static SharedPosition ToSharedPosition(BitunixPosition p) => new(null!, p.Symbol, p.Quantity, p.UpdateTime)
        {
            AverageOpenPrice = p.AverageOpenPrice,
            PositionSide = p.Side == PositionSide.Short ? SharedPositionSide.Short : SharedPositionSide.Long,
            PositionMode = p.PositionMode == PositionMode.Hedge ? SharedPositionMode.HedgeMode : SharedPositionMode.OneWay,
            UnrealizedPnl = p.UnrealizedPnl,
            LiquidationPrice = p.LiquidationPrice,
            Leverage = p.Leverage
        };

        /// <summary>
        /// UNVERIFIED LIVE, best-effort mapping - Bitunix has no "set TP/SL on an existing position" endpoint
        /// at all (confirmed: TP/SL is only ever settable inline on PlaceOrderAsync or ModifyOrderAsync,
        /// referencing a specific order, never a bare position). This finds the position's most likely
        /// originating order (the most recent non-reduce-only order for this symbol/side, open first then
        /// history) and calls ModifyOrderAsync on it. Confirmed correct behavior requires a real, careful
        /// live test before this is trusted - see doc/CheckExchangeApiImplementation.md.
        /// </summary>
        public async Task<HttpResult<string>> SetPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, decimal triggerPrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            var symbol = $"{baseAsset}{quoteAsset}".ToUpperInvariant();
            var order = await FindOriginatingOrderAsync(symbol, positionSide, ct);
            if (order == null)
                return Failure(new BitunixError(null, $"No originating order found to attach {(isTakeProfit ? "take profit" : "stop loss")} to for {symbol} {positionSide}"));

            var result = isTakeProfit
                ? await _futuresApi.Trading.ModifyOrderAsync(symbol, orderId: order.OrderId, takeProfitPrice: triggerPrice, ct: ct)
                : await _futuresApi.Trading.ModifyOrderAsync(symbol, orderId: order.OrderId, stopLossPrice: triggerPrice, ct: ct);

            return result.Success ? Success(result.Data.OrderId) : Failure(result.Error);
        }

        /// <summary>See SetPositionTpSlAsync's doc comment - same best-effort/unverified caveat applies.</summary>
        // No position-level trailing-stop concept on Bitunix - only TP/SL exist, and even those are
        // best-effort (see this class's own SetPositionTpSlAsync doc comment). Callers must check
        // SupportsNativeTrailingStop and fall back to FuturesTrailingTpService's polling emulation.
        public bool SupportsNativeTrailingStop => false;

        public Task<HttpResult<string>> SetNativeTrailingStopAsync(string baseAsset, string quoteAsset, decimal? trailingDistance, decimal? activePrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
            => throw new NotSupportedException("Bitunix has no native trailing-stop position attribute - check SupportsNativeTrailingStop before calling this.");

        public async Task<bool> CancelPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            var symbol = $"{baseAsset}{quoteAsset}".ToUpperInvariant();
            var order = await FindOriginatingOrderAsync(symbol, positionSide, ct);
            if (order == null)
                return true; // nothing open to attach/clear a TP/SL on - treat as already-cleared, matching FakeChildTradingClient's convention for "nothing to do"

            var result = isTakeProfit
                ? await _futuresApi.Trading.ModifyOrderAsync(symbol, orderId: order.OrderId, takeProfitPrice: 0m, ct: ct)
                : await _futuresApi.Trading.ModifyOrderAsync(symbol, orderId: order.OrderId, stopLossPrice: 0m, ct: ct);
            return result.Success;
        }

        private async Task<BitunixOrder?> FindOriginatingOrderAsync(string symbol, SharedPositionSide positionSide, CancellationToken ct)
        {
            var bitunixSide = positionSide == SharedPositionSide.Short ? OrderSide.Sell : OrderSide.Buy;
            var open = await _futuresApi.Trading.GetOpenOrdersAsync(symbol: symbol, ct: ct);
            var candidate = open.Success ? open.Data.Orders.Where(x => x.Side == bitunixSide && x.ReduceOnly != true).OrderByDescending(x => x.CreateTime).FirstOrDefault() : null;
            if (candidate != null)
                return candidate;

            var history = await _futuresApi.Trading.GetOrderHistoryAsync(symbol: symbol, status: OrderStatus.Filled, limit: 20, ct: ct);
            return history.Success ? history.Data.Orders.Where(x => x.Side == bitunixSide && x.ReduceOnly != true).OrderByDescending(x => x.CreateTime).FirstOrDefault() : null;
        }

        // No standalone "get current position mode" endpoint exists on Bitunix - PositionMode is only ever
        // reported as a field on other responses (balance, order, position). The balance call is the only one
        // that's always available even with zero open positions/orders.
        public async Task<SharedPositionMode> GetPositionModeAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var result = await _futuresApi.Account.GetBalancesAsync(MarginAsset, ct);
            if (!result.Success)
                return SharedPositionMode.OneWay;

            return result.Data.PositionMode == PositionMode.Hedge ? SharedPositionMode.HedgeMode : SharedPositionMode.OneWay;
        }

        public async Task<IReadOnlyDictionary<(string Symbol, SharedPositionSide Side), SharedMarginMode>> GetPositionMarginModesAsync(CancellationToken ct)
        {
            var result = await _futuresApi.Trading.GetPositionsAsync(ct: ct);
            if (!result.Success)
                return new Dictionary<(string, SharedPositionSide), SharedMarginMode>();

            var modes = new Dictionary<(string, SharedPositionSide), SharedMarginMode>();
            foreach (var position in result.Data)
            {
                var side = position.Side == PositionSide.Short ? SharedPositionSide.Short : SharedPositionSide.Long;
                modes[(position.Symbol.ToUpperInvariant(), side)] = position.MarginMode == MarginMode.Isolation ? SharedMarginMode.Isolated : SharedMarginMode.Cross;
            }
            return modes;
        }

        public async Task<decimal?> GetLastPriceAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var symbol = $"{baseAsset}{quoteAsset}".ToUpperInvariant();
            var result = await _futuresApi.ExchangeData.GetTickersAsync([symbol], ct);
            if (!result.Success || result.Data.Length == 0)
                return null;

            return result.Data[0].LastPrice > 0 ? result.Data[0].LastPrice : result.Data[0].MarkPrice;
        }

        public async Task<IReadOnlyDictionary<string, decimal>> GetLastPricesAsync(IReadOnlyList<(string BaseAsset, string QuoteAsset)> symbols, CancellationToken ct)
        {
            if (symbols.Count == 0)
                return new Dictionary<string, decimal>();

            // Unlike Bybit/Bitget's shared "all tickers" call, Bitunix's native ticker endpoint accepts the
            // exact symbol list - no need to overfetch and filter client-side.
            var symbolStrings = symbols.Select(x => $"{x.BaseAsset}{x.QuoteAsset}".ToUpperInvariant()).ToList();
            var result = await _futuresApi.ExchangeData.GetTickersAsync(symbolStrings, ct);
            if (!result.Success)
                return new Dictionary<string, decimal>();

            return result.Data
                .Where(x => x.LastPrice > 0 || x.MarkPrice > 0)
                .ToDictionary(x => x.Symbol.ToUpperInvariant(), x => x.LastPrice > 0 ? x.LastPrice : x.MarkPrice, StringComparer.OrdinalIgnoreCase);
        }

        // Account-wide (not per-symbol like Bybit) and blocked while any position/order is open anywhere on
        // the account (confirmed via IBitunixRestClientFuturesApiAccount's own doc comment) - fails safe per
        // the interface's own "leaves the account as it was" contract; predictably returns false whenever the
        // account already holds any position/order at all, which will be the common case for an active account.
        public async Task<bool> TrySetHedgeModeAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var result = await _futuresApi.Account.SetPositionModeAsync(PositionMode.Hedge, ct);
            return result.Success;
        }

        public async Task<decimal?> GetMaxMarketOrderQuantityAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var symbol = $"{baseAsset}{quoteAsset}".ToUpperInvariant();
            var result = await _futuresApi.ExchangeData.GetContractsAsync([symbol], ct);
            return result.Success && result.Data.Length > 0 ? result.Data[0].MaxMarketOrderQuantity : null;
        }

        public async Task<decimal?> GetTotalEquityAsync(CancellationToken ct)
            => (await GetAccountBalanceSummaryAsync(ct))?.Equity;

        public async Task<ChildAccountBalanceSummary?> GetAccountBalanceSummaryAsync(CancellationToken ct)
        {
            var result = await _futuresApi.Account.GetBalancesAsync(MarginAsset, ct);
            if (!result.Success)
                return null;

            var unrealizedPnl = result.Data.CrossUnrealizedPnl + result.Data.IsolationUnrealizedPnl;
            var walletBalance = result.Data.Available + result.Data.Margin;
            return new ChildAccountBalanceSummary(walletBalance + unrealizedPnl, walletBalance, result.Data.Available, unrealizedPnl);
        }

        public async Task<(IReadOnlyList<ClosedPnlEntry>? Items, string? NextCursor)> GetClosedPnlAsync(DateTime startTime, DateTime endTime, string? cursor, CancellationToken ct)
        {
            var skip = long.TryParse(cursor, out var parsed) ? parsed : 0;
            const long limit = 100;
            var result = await _futuresApi.Trading.GetPositionHistoryAsync(startTime: startTime, endTime: endTime, skip: skip, limit: limit, ct: ct);
            if (!result.Success)
                return (null, null);

            var items = result.Data.Positions.Select(x => new ClosedPnlEntry(
                x.PositionId,
                x.Symbol,
                x.Side == PositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy,
                x.MaxQuantity ?? 0m,
                x.EntryPrice ?? 0m,
                x.ClosePrice ?? 0m,
                x.RealizedPnl ?? 0m,
                null,
                x.Fee,
                x.UpdateTime ?? DateTime.UtcNow,
                x.Leverage)).ToList();

            var nextCursor = result.Data.Positions.Length >= limit ? (skip + limit).ToString() : null;
            return (items, nextCursor);
        }

        public async Task<HttpResult<decimal>> SetLeverageAsync(string baseAsset, string quoteAsset, decimal leverage, SharedPositionSide? positionSide, CancellationToken ct)
        {
            var symbol = $"{baseAsset}{quoteAsset}".ToUpperInvariant();
            var result = await _futuresApi.Account.SetLeverageAsync(symbol, MarginAsset, (int)leverage, ct);
            return result.Success ? SuccessValue((decimal)result.Data.Leverage) : FailureValue<decimal>(result.Error);
        }

        private static HttpResult<string> Success(string orderId) =>
            new HttpResult<string>("Bitunix", orderId, null);

        private static HttpResult<T> SuccessValue<T>(T data) =>
            new HttpResult<T>("Bitunix", data, null);

        // WebError, not ServerError - confirmed via reflection that ServerError's own Message property comes
        // back empty for a plain (ErrorType, description) ErrorInfo (only ErrorDescription is populated, not
        // Message, and every caller elsewhere in this codebase reads .Message, not .ErrorDescription).
        // WebError(message, exception) is the one CryptoExchange.Net.Objects.Error subtype whose Message
        // reliably carries the text through - the raw Bitunix error code is embedded in that message text
        // itself instead, matching the exact same "raw exchange error code embedded in the message" pattern
        // CopyTradeExecutor already uses for Bybit price-band rejections.
        private static HttpResult<string> Failure(BitunixError? error) =>
            new HttpResult<string>("Bitunix", null, new WebError($"[{error?.Code}] {error?.Message ?? "Unknown Bitunix error"}", null));

        private static HttpResult<T> FailureValue<T>(BitunixError? error) =>
            new HttpResult<T>("Bitunix", default, new WebError($"[{error?.Code}] {error?.Message ?? "Unknown Bitunix error"}", null));
    }
}
