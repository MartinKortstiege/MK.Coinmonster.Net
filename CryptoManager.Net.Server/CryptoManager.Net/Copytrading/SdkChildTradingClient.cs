using Bybit.Net.Enums;
using CryptoClients.Net.Interfaces;
using CryptoClients.Net.Models;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Copytrading
{
    public class SdkChildTradingClientFactory : IChildTradingClientFactory
    {
        private readonly IExchangeUserClientProvider _clientProvider;

        public SdkChildTradingClientFactory(IExchangeUserClientProvider clientProvider)
        {
            _clientProvider = clientProvider;
        }

        public IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode)
            => new SdkChildTradingClient(_clientProvider, childAccount, tradingMode);
    }

    public class SdkChildTradingClient : IChildTradingClient
    {
        private readonly IExchangeRestClient _client;
        private readonly UserApiKey _account;
        private readonly TradingMode _tradingMode;

        public SdkChildTradingClient(IExchangeUserClientProvider clientProvider, UserApiKey account, TradingMode tradingMode)
        {
            _account = account;
            _tradingMode = tradingMode;

            var apiCredential = ExchangeCredentials.CreateCredentialsForExchange(account.Exchange, new DynamicCredentials(tradingMode, account.Key, account.Secret, account.Pass));
            var credentials = ExchangeCredentials.CreateFrom(account.Exchange, apiCredential);
            var environments = new Dictionary<string, string?> { { account.Exchange, account.Environment } };
            // Must be unique per UserApiKey, not per app UserId - IExchangeUserClientProvider.GetRestClient
            // caches by this string alone (CryptoClients.Net's per-exchange providers, e.g.
            // BybitUserClientProvider, return the EXISTING cached client on a hit and silently ignore the
            // credentials argument entirely). A Master and Child account belonging to the same app user
            // (the normal case - one person's own two exchange API keys) would otherwise collide on the same
            // cache key, meaning "the Child client" could silently BE the Master client (or vice versa,
            // whichever credentials got cached first), depending purely on call order within the process's
            // lifetime. Confirmed live: a manual Close/Copy action resolving both clients back-to-back in the
            // same request hit exactly this - one side silently operated against the wrong account. Matches
            // the cache-key convention BalancesController.cs already uses for the same reason
            // ($"{UserId}-{key.Id}-{mode}").
            _client = clientProvider.GetRestClient($"{account.UserId}-{account.Id}-{tradingMode}", credentials, environments);
        }

        public async Task<IReadOnlyList<SymbolRules>> GetAllSymbolRulesAsync(CancellationToken ct)
        {
            if (_tradingMode == TradingMode.Spot)
            {
                var result = await _client.GetSpotSymbolsAsync(_account.Exchange, new GetSymbolsRequest(_tradingMode), ct);
                if (!result.Success)
                    return [];

                return result.Data.Select(x => new SymbolRules(x.BaseAsset, x.QuoteAsset, x.Trading, x.MinTradeQuantity, x.MinNotionalValue, x.QuantityStep, x.QuantityDecimals)).ToList();
            }
            else
            {
                var result = await _client.GetFuturesSymbolsAsync(_account.Exchange, new GetSymbolsRequest(_tradingMode, BuildFuturesExchangeParameters(_account.Exchange)), ct);
                if (!result.Success)
                    return [];

                return result.Data.Select(x => new SymbolRules(x.BaseAsset, x.QuoteAsset, x.Trading, x.MinTradeQuantity, x.MinNotionalValue, x.QuantityStep, x.QuantityDecimals)).ToList();
            }
        }

        public async Task<ExchangeWebResult<string>> PlaceMarketOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, string clientOrderId, decimal? referencePrice, bool reduceOnly, SharedPositionSide? positionSide, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);

            if (_tradingMode == TradingMode.Spot)
            {
                // No leverage/position concept on Spot - reduceOnly doesn't apply, PlaceSpotOrderRequest has
                // no equivalent parameter.
                // Some exchanges require a price to be sent even for market orders so they can calculate a
                // slippage and simulate a market order even if the exchange doesn't directly support it.
                // Same check OrdersController.PlaceOrderAsync already uses for user-placed orders.
                decimal? price = null;
                var orderClient = _client.GetSpotOrderClient(_account.Exchange);
                if (orderClient != null && orderClient.PlaceSpotOrderOptions.RequiredOptionalParameters.Any(x => x.Name == nameof(PlaceSpotOrderRequest.Price)))
                    price = referencePrice;

                var result = await _client.PlaceSpotOrderAsync(_account.Exchange, new PlaceSpotOrderRequest(symbol, side, SharedOrderType.Market, SharedQuantity.Base(quantity), price, null, clientOrderId), ct);
                return result.As(result.Data?.Id!);
            }
            else
            {
                decimal? futuresPrice = null;
                var futuresOrderClient = _client.GetFuturesOrderClient(_tradingMode, _account.Exchange);
                if (futuresOrderClient != null && futuresOrderClient.PlaceFuturesOrderOptions.RequiredOptionalParameters.Any(x => x.Name == nameof(PlaceFuturesOrderRequest.Price)))
                    futuresPrice = referencePrice;

                // PositionSide is "Required when in hedge mode, ignored in one-way mode" (SharedApis' own
                // doc comment) - null here for a OneWay account/symbol, the actual Long/Short side for a
                // Hedge one (see GetPositionModeAsync/IChildTradingClient's doc comment on why this can't be
                // hardcoded one way or the other).
                var result = await _client.PlaceFuturesOrderAsync(_account.Exchange, new PlaceFuturesOrderRequest(symbol, side, SharedOrderType.Market, SharedQuantity.Base(quantity), futuresPrice, reduceOnly: reduceOnly, clientOrderId: clientOrderId) { PositionSide = positionSide }, ct);
                return result.As(result.Data?.Id!);
            }
        }

        public async Task<ExchangeWebResult<string>> PlaceLimitOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, decimal price, string clientOrderId, SharedPositionSide? positionSide, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);
            var result = await _client.PlaceFuturesOrderAsync(_account.Exchange, new PlaceFuturesOrderRequest(symbol, side, SharedOrderType.Limit, SharedQuantity.Base(quantity), price, reduceOnly: false, clientOrderId: clientOrderId) { PositionSide = positionSide }, ct);
            return result.As(result.Data?.Id!);
        }

        public async Task<ChildOrderSnapshot?> GetOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);

            if (_tradingMode == TradingMode.Spot)
            {
                var result = await _client.GetSpotOrderAsync(_account.Exchange, new GetOrderRequest(symbol, orderId), ct);
                if (!result.Success)
                    return null;

                return ToSnapshot(result.Data.OrderId, result.Data.ClientOrderId, result.Data.Status, result.Data.AveragePrice, result.Data.QuantityFilled?.QuantityInBaseAsset, result.Data.OrderType, result.Data.OrderPrice, result.Data.OrderQuantity, result.Data.SharedSymbol);
            }
            else
            {
                var result = await _client.GetFuturesOrderAsync(_account.Exchange, new GetOrderRequest(symbol, orderId), ct);
                if (!result.Success)
                    return null;

                return ToSnapshot(result.Data.OrderId, result.Data.ClientOrderId, result.Data.Status, result.Data.AveragePrice, result.Data.QuantityFilled?.QuantityInBaseAsset, result.Data.OrderType, result.Data.OrderPrice, result.Data.OrderQuantity, result.Data.SharedSymbol);
            }
        }

        public async Task<IReadOnlyList<ChildOrderSnapshot>> GetOpenOrdersAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);

            if (_tradingMode == TradingMode.Spot)
            {
                var result = await _client.GetSpotOpenOrdersAsync(_account.Exchange, new GetOpenOrdersRequest(symbol), ct);
                if (!result.Success)
                    return [];

                return result.Data.Select(x => ToSnapshot(x.OrderId, x.ClientOrderId, x.Status, x.AveragePrice, x.QuantityFilled?.QuantityInBaseAsset, x.OrderType, x.OrderPrice, x.OrderQuantity, x.SharedSymbol)).ToList();
            }
            else
            {
                var result = await _client.GetFuturesOpenOrdersAsync(_account.Exchange, new GetOpenOrdersRequest(symbol), ct);
                if (!result.Success)
                    return [];

                return result.Data.Select(x => ToSnapshot(x.OrderId, x.ClientOrderId, x.Status, x.AveragePrice, x.QuantityFilled?.QuantityInBaseAsset, x.OrderType, x.OrderPrice, x.OrderQuantity, x.SharedSymbol)).ToList();
            }
        }

        public async Task<IReadOnlyList<ChildOrderSnapshot>> GetAllOpenOrdersAsync(CancellationToken ct)
        {
            if (_tradingMode == TradingMode.Spot)
                return [];

            var result = await _client.GetFuturesOpenOrdersAsync(_account.Exchange, new GetOpenOrdersRequest(_tradingMode, BuildFuturesExchangeParameters(_account.Exchange)), ct);
            if (!result.Success)
                return [];

            return result.Data.Select(x => ToSnapshot(x.OrderId, x.ClientOrderId, x.Status, x.AveragePrice, x.QuantityFilled?.QuantityInBaseAsset, x.OrderType, x.OrderPrice, x.OrderQuantity, x.SharedSymbol)).ToList();
        }

        public async Task<bool> CancelOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);

            var result = _tradingMode == TradingMode.Spot
                ? await _client.CancelSpotOrderAsync(_account.Exchange, new CancelOrderRequest(symbol, orderId), ct)
                : await _client.CancelFuturesOrderAsync(_account.Exchange, new CancelOrderRequest(symbol, orderId), ct);

            return result.Success;
        }

        public async Task<IReadOnlyList<SharedPosition>> GetPositionsAsync(CancellationToken ct)
        {
            // No position concept on Spot in this codebase (see MasterTrackingState.SpotPositions, which is
            // inferred purely from observed fills, not a REST snapshot).
            if (_tradingMode == TradingMode.Spot)
                return [];

            var result = await _client.GetPositionsAsync(_account.Exchange, new GetPositionsRequest(_tradingMode, BuildFuturesExchangeParameters(_account.Exchange)), ct);
            return result.Success ? result.Data : [];
        }

        public async Task<ExchangeWebResult<string>> SetPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, decimal triggerPrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);
            var request = new SetTpSlRequest(symbol, positionSide, isTakeProfit ? SharedTpSlSide.TakeProfit : SharedTpSlSide.StopLoss, triggerPrice, BuildFuturesExchangeParameters(_account.Exchange))
            {
                PositionMode = positionMode
            };
            var result = await _client.SetFuturesTpSlAsync(_account.Exchange, request, ct);
            return result.As(result.Data?.Id ?? string.Empty);
        }

        public async Task<bool> CancelPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);
            var request = new CancelTpSlRequest(symbol, positionMode, positionSide, isTakeProfit ? SharedTpSlSide.TakeProfit : SharedTpSlSide.StopLoss, BuildFuturesExchangeParameters(_account.Exchange));
            var result = await _client.CancelFuturesTpSlAsync(_account.Exchange, request, ct);
            return result.Success;
        }

        /// <summary>
        /// Bybit's position mode is configurable per symbol (SharedPositionModeSelection.PerSymbol), so this
        /// must be queried per (baseAsset, quoteAsset) rather than assumed once for the whole account.
        /// Defensive default: OneWay if the exchange call fails, since that's this app's long-standing
        /// assumption and callers already handle a OneWay account/symbol correctly everywhere - failing
        /// closed to the previously-only-supported mode is safer than guessing Hedge.
        /// </summary>
        public async Task<SharedPositionMode> GetPositionModeAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);
            var result = await _client.GetPositionModeAsync(_account.Exchange, new GetPositionModeRequest(symbol, BuildFuturesExchangeParameters(_account.Exchange)), ct);
            return result.Success ? result.Data.PositionMode : SharedPositionMode.OneWay;
        }

        /// <summary>
        /// Bybit-native call (see IChildTradingClient.GetPositionMarginModesAsync's doc comment for why this
        /// can't go through the shared GetPositionsAsync wrapper) via the same already-authenticated
        /// IExchangeRestClient this class already holds (IExchangeRestClient.Bybit exposes the native
        /// Bybit.Net client directly) - no separate client is constructed, this is one additional REST call
        /// on top of the existing shared GetPositionsAsync call, not one per symbol/position.
        /// </summary>
        public async Task<IReadOnlyDictionary<(string Symbol, SharedPositionSide Side), SharedMarginMode>> GetPositionMarginModesAsync(CancellationToken ct)
        {
            if (_tradingMode == TradingMode.Spot || !string.Equals(_account.Exchange, "Bybit", StringComparison.OrdinalIgnoreCase))
                return new Dictionary<(string, SharedPositionSide), SharedMarginMode>();

            var result = await _client.Bybit.V5Api.Trading.GetPositionsAsync(Category.Linear, settleAsset: "USDT", ct: ct);
            if (!result.Success)
                return new Dictionary<(string, SharedPositionSide), SharedMarginMode>();

            var modes = new Dictionary<(string, SharedPositionSide), SharedMarginMode>();
            foreach (var position in result.Data.List)
            {
                var side = position.Side == PositionSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long;
                modes[(position.Symbol.ToUpperInvariant(), side)] = position.TradeMode == TradeMode.Isolated ? SharedMarginMode.Isolated : SharedMarginMode.Cross;
            }
            return modes;
        }

        /// <summary>
        /// Some exchanges (confirmed: Bybit) require either a Symbol or a SettleAsset exchange parameter
        /// when listing futures symbols without a specific symbol filter. See SdkMasterEventSource's
        /// identical helper for the full rationale/limitation (defaults to USDT, wrong for USDC-margined
        /// contracts on exchanges that separate them).
        /// </summary>
        private static ExchangeParameters BuildFuturesExchangeParameters(string exchange)
            => new ExchangeParameters(new ExchangeParameter(exchange, "SettleAsset", "USDT"));

        private static ChildOrderSnapshot ToSnapshot(string orderId, string? clientOrderId, SharedOrderStatus status, decimal? averagePrice, decimal? quantityFilled, SharedOrderType type, decimal? orderPrice, SharedOrderQuantity? orderQuantity, SharedSymbol? sharedSymbol)
            => new(orderId, clientOrderId, status, averagePrice, quantityFilled, type, orderPrice,
                orderQuantity?.QuantityInBaseAsset ?? orderQuantity?.QuantityInContracts ?? orderQuantity?.QuantityInQuoteAsset ?? 0m,
                sharedSymbol);
    }
}
