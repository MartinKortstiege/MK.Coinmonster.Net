using Bitget.Net.Enums;
using Bybit.Net.Enums;
using Bybit.Net.Objects.Models.V5;
using CryptoClients.Net.Interfaces;
using CryptoClients.Net.Models;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.Text.Json;

namespace CryptoManager.Net.Copytrading
{
    public class SdkChildTradingClientFactory : IChildTradingClientFactory
    {
        private readonly IExchangeUserClientProvider _clientProvider;
        private readonly ILoggerFactory _loggerFactory;

        public SdkChildTradingClientFactory(IExchangeUserClientProvider clientProvider, ILoggerFactory loggerFactory)
        {
            _clientProvider = clientProvider;
            _loggerFactory = loggerFactory;
        }

        // applySymbolMapping is handled by the wrapping MappingAwareChildTradingClientFactory - this raw
        // per-exchange factory always returns the unwrapped client, same as before this parameter existed.
        public IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode, bool applySymbolMapping = false)
            => new SdkChildTradingClient(_clientProvider, _loggerFactory.CreateLogger<SdkChildTradingClient>(), childAccount, tradingMode);
    }

    public class SdkChildTradingClient : IChildTradingClient
    {
        private readonly IExchangeRestClient _client;
        private readonly ILogger _logger;
        private readonly UserApiKey _account;
        private readonly TradingMode _tradingMode;

        public SdkChildTradingClient(IExchangeUserClientProvider clientProvider, ILogger logger, UserApiKey account, TradingMode tradingMode)
        {
            _logger = logger;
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

                return result.Data.Select(x => new SymbolRules(x.BaseAsset, x.QuoteAsset, x.Trading, x.MinTradeQuantity, x.MinNotionalValue, x.QuantityStep, x.QuantityDecimals, x.PriceStep, x.PriceDecimals)).ToList();
            }
            else
            {
                var result = await _client.GetFuturesSymbolsAsync(_account.Exchange, new GetSymbolsRequest(_tradingMode, BuildFuturesExchangeParameters(_account.Exchange)), ct);
                if (!result.Success)
                    return [];

                return result.Data.Select(x => new SymbolRules(x.BaseAsset, x.QuoteAsset, x.Trading, x.MinTradeQuantity, x.MinNotionalValue, x.QuantityStep, x.QuantityDecimals, x.PriceStep, x.PriceDecimals)).ToList();
            }
        }

        public async Task<HttpResult<string>> PlaceMarketOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, string clientOrderId, decimal? referencePrice, bool reduceOnly, SharedPositionSide? positionSide, CancellationToken ct, decimal? slippageTolerancePct = null)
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
                if (orderClient != null && orderClient.PlaceSpotOrderOptions.RequiredOptionalParameters.Any(x => x.Names.Contains(nameof(PlaceSpotOrderRequest.Price))))
                    price = referencePrice;

                var result = await _client.PlaceSpotOrderAsync(_account.Exchange, new PlaceSpotOrderRequest(symbol, side, SharedOrderType.Market, SharedQuantity.Base(quantity), price, null, clientOrderId), ct);
                return new HttpResult<string>(result.Exchange, result.Data?.Id!, result.Error);
            }
            else if (string.Equals(_account.Exchange, "Bybit", StringComparison.OrdinalIgnoreCase))
            {
                // Confirmed via reflection: Bybit's PlaceFuturesOrderOptions.RequiredOptionalParameters is
                // empty, so the shared PlaceFuturesOrderAsync path below never actually sends referencePrice
                // to Bybit at all for a Market order (it really is a plain, priceless Market order there) -
                // the repeated live "-10020 ... order price is higher than the maximum buying price"
                // rejections (Bybit error 30208, e.g. LINKUSDT/NEARUSDT) were never caused by a stale
                // reference price reaching Bybit, since none ever did. The real cause is Bybit's own
                // internal Market-order slippage protection, which rejects an order whose estimated fill
                // would move too far from the current price using an undocumented default tolerance -
                // apparently too tight for some symbols/conditions - independent of anything the client
                // sends. Bybit exposes an explicit override for this (slippageToleranceType/
                // slippageTolerance) only through its native API, not CryptoExchange.Net's SharedApis -
                // bypass the shared wrapper here, same pattern as GetPositionMarginModesAsync. 5% is
                // comfortably inside Bybit's allowed range ([0.01, 10]) and generous enough that this
                // shouldn't reject under normal market conditions, while still protecting against a
                // genuinely broken price.
                var bybitSymbol = $"{baseAsset}{quoteAsset}".ToUpperInvariant();
                var bybitSide = side == SharedOrderSide.Buy ? OrderSide.Buy : OrderSide.Sell;
                // PositionIdx is Bybit's native equivalent of positionSide - OneWayMode for a OneWay
                // account/symbol, the actual Buy/SellHedgeMode slot for a Hedge one (see
                // GetPositionModeAsync/IChildTradingClient's doc comment on why this can't be hardcoded one
                // way or the other).
                var positionIdx = positionSide == null ? PositionIdx.OneWayMode : positionSide == SharedPositionSide.Long ? PositionIdx.BuyHedgeMode : PositionIdx.SellHedgeMode;
                var nativeResult = await _client.Bybit.V5Api.Trading.PlaceOrderAsync(Category.Linear, bybitSymbol, bybitSide, NewOrderType.Market, quantity,
                    positionIdx: positionIdx, reduceOnly: reduceOnly, clientOrderId: clientOrderId,
                    slippageToleranceType: SlippageToleranceType.Percentage, slippageTolerance: slippageTolerancePct ?? 5m, ct: ct);
                return new HttpResult<string>(nativeResult.Exchange, nativeResult.Data?.OrderId!, nativeResult.Error);
            }
            else
            {
                decimal? futuresPrice = null;
                var futuresOrderClient = _client.GetFuturesOrderClient(_tradingMode, _account.Exchange);
                if (futuresOrderClient != null && futuresOrderClient.PlaceFuturesOrderOptions.RequiredOptionalParameters.Any(x => x.Names.Contains(nameof(PlaceFuturesOrderRequest.Price))))
                    futuresPrice = referencePrice;

                // PositionSide is "Required when in hedge mode, ignored in one-way mode" (SharedApis' own
                // doc comment) - null here for a OneWay account/symbol, the actual Long/Short side for a
                // Hedge one (see GetPositionModeAsync/IChildTradingClient's doc comment on why this can't be
                // hardcoded one way or the other).
                var request = new PlaceFuturesOrderRequest(symbol, side, SharedOrderType.Market, SharedQuantity.Base(quantity), futuresPrice, reduceOnly: reduceOnly, clientOrderId: clientOrderId) { PositionSide = positionSide, ExchangeParameters = BuildFuturesExchangeParameters(_account.Exchange) };
                var result = await _client.PlaceFuturesOrderAsync(_account.Exchange, request, ct);

                // Confirmed live against Bitget (2026-08-10): a Market order can be rejected with "[45121]
                // ... reasonable mark price deviates too much from the market, and your current leveraged
                // position opening risk is high" even with no client-supplied price involved at all (futuresPrice
                // stays null here - confirmed via reflection Bitget's shared PlaceFuturesOrderOptions never
                // marks Price as required) and no unusual account exposure (confirmed live: plenty of free
                // margin, symbol flat beforehand) - this is Bitget's own server-side mark-price/risk snapshot
                // rejecting the order, unrelated to anything this client controls. Unlike Bybit (which exposes
                // a native slippageTolerance override - see the Bybit branch above), Bitget's native
                // PlaceOrderAsync has no equivalent parameter at all (confirmed via reflection) - there is
                // nothing to loosen client-side, only retrying and waiting it out. Checked via Error.ErrorCode,
                // not Error.Message - the raw "45121" only appears in the SDK's own internal debug-log line
                // ("[ServerError.Unknown] 45121: ..."), not in the Message text an application actually
                // receives on the result object. Up to 3 attempts total (1 original + 2 retries), 2s apart -
                // confirmed live the rejection can persist across two consecutive attempts back to back (not
                // always a single momentary blip), so one retry alone wasn't always enough; bounded to 3 so a
                // sustained/non-transient case still fails within a few seconds rather than retrying forever.
                // Reusing the same clientOrderId on each retry is safe - every prior attempt was rejected
                // outright, never accepted by the exchange.
                for (var attempt = 0; !result.Success && attempt < 2 && string.Equals(_account.Exchange, "Bitget", StringComparison.OrdinalIgnoreCase) && result.Error?.ErrorCode == "45121"; attempt++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                    result = await _client.PlaceFuturesOrderAsync(_account.Exchange, request, ct);
                }

                return new HttpResult<string>(result.Exchange, result.Data?.Id!, result.Error);
            }
        }

        public async Task<HttpResult<string>> PlaceLimitOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, decimal price, string clientOrderId, SharedPositionSide? positionSide, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);
            var result = await _client.PlaceFuturesOrderAsync(_account.Exchange, new PlaceFuturesOrderRequest(symbol, side, SharedOrderType.Limit, SharedQuantity.Base(quantity), price, reduceOnly: false, clientOrderId: clientOrderId) { PositionSide = positionSide, ExchangeParameters = BuildFuturesExchangeParameters(_account.Exchange) }, ct);
            return new HttpResult<string>(result.Exchange, result.Data?.Id!, result.Error);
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
                // Confirmed live (2026-08-07, real Bitget Demo account, group 12/link 14 BTC+DOGE manual
                // sync): without ExchangeParameters, this call fails outright with "Required exchange
                // parameter `ProductType` for exchange `Bitget` is missing" - a symbol+orderId already
                // disambiguating the request (per Bybit's documented "Symbol OR SettleAsset" rule) turned
                // out NOT to exempt Bitget from also needing ProductType/MarginAsset here, contrary to
                // CheckExchangeApiImplementation.md's earlier, explicitly-unverified assumption that it
                // would. The real order had already filled by the time this ran - the failed call was
                // silently swallowed by the `if (!result.Success) return null` below, which PollForFillAsync
                // (CopyTradeExecutor) reads as "not filled yet"; after exhausting its retries it cancels the
                // (already-filled) order and reports a false "OrderNotFilled" - the order/position itself
                // was always fine, only this status check was blind to it.
                var result = await _client.GetFuturesOrderAsync(_account.Exchange, new GetOrderRequest(symbol, orderId) { ExchangeParameters = BuildFuturesExchangeParameters(_account.Exchange) }, ct);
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
                // Same missing-ExchangeParameters gap as GetOrderAsync above - applied here too rather than
                // waiting for a second live failure to prove it independently.
                var result = await _client.GetFuturesOpenOrdersAsync(_account.Exchange, new GetOpenOrdersRequest(symbol) { ExchangeParameters = BuildFuturesExchangeParameters(_account.Exchange) }, ct);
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

            // Same missing-ExchangeParameters gap as GetOrderAsync's own comment - a stray unfilled order
            // cancel silently no-op'ing for the same reason would leave it resting on the book instead of
            // actually being cancelled.
            var result = _tradingMode == TradingMode.Spot
                ? await _client.CancelSpotOrderAsync(_account.Exchange, new CancelOrderRequest(symbol, orderId), ct)
                : await _client.CancelFuturesOrderAsync(_account.Exchange, new CancelOrderRequest(symbol, orderId) { ExchangeParameters = BuildFuturesExchangeParameters(_account.Exchange) }, ct);

            return result.Success;
        }

        public async Task<IReadOnlyList<SharedPosition>> GetPositionsAsync(CancellationToken ct)
        {
            // No position concept on Spot in this codebase (see MasterTrackingState.SpotPositions, which is
            // inferred purely from observed fills, not a REST snapshot).
            if (_tradingMode == TradingMode.Spot)
                return [];

            if (string.Equals(_account.Exchange, "Bybit", StringComparison.OrdinalIgnoreCase) && _tradingMode == TradingMode.PerpetualLinear)
                return await GetBybitPositionsAsync(ct);

            var result = await _client.GetPositionsAsync(_account.Exchange, new GetPositionsRequest(_tradingMode, BuildFuturesExchangeParameters(_account.Exchange)), ct);
            if (!result.Success)
            {
                _logger.LogWarning("SdkChildTradingClient: failed to fetch positions for account {AccountId} ({Exchange}, {Environment}), mode {TradingMode}: {ErrorCode} {Error}",
                    _account.Id, _account.Exchange, _account.Environment, _tradingMode, result.Error?.ErrorCode, result.Error?.Message);
                return [];
            }

            return result.Data;
        }

        /// <summary>
        /// Bybit-native, bypassing the shared GetPositionsAsync entirely - confirmed via source
        /// (Bybit.Net's own IFuturesOrderRestClient.GetPositionsAsync implementation): the shared adapter
        /// calls the native endpoint with no `limit` and no pagination/cursor-following at all, silently
        /// capped at Bybit's own default page size (20) for that endpoint. Reported live: 68 real positions
        /// on the Master account, only 20 ever shown on the dashboard. Also still needs the USDT/USDC
        /// settle-asset loop from before (a single SettleAsset exchange parameter only ever returns one of
        /// the two margin currencies) - both loops combined here since they're both Bybit-only concerns.
        /// </summary>
        private async Task<IReadOnlyList<SharedPosition>> GetBybitPositionsAsync(CancellationToken ct)
        {
            var positions = new List<SharedPosition>();
            foreach (var settleAsset in new[] { "USDT", "USDC" })
            {
                string? cursor = null;
                do
                {
                    var result = await _client.Bybit.V5Api.Trading.GetPositionsAsync(Category.Linear, settleAsset: settleAsset, limit: 200, cursor: cursor, ct: ct);
                    if (!result.Success)
                    {
                        _logger.LogWarning("SdkChildTradingClient: failed to fetch positions for account {AccountId} ({Exchange}, {Environment}), mode {TradingMode}, settleAsset {SettleAsset}: {ErrorCode} {Error}",
                            _account.Id, _account.Exchange, _account.Environment, _tradingMode, settleAsset, result.Error?.ErrorCode, result.Error?.Message);
                        break;
                    }

                    positions.AddRange(result.Data.List.Select(ToSharedPosition));
                    cursor = string.IsNullOrEmpty(result.Data.NextPageCursor) ? null : result.Data.NextPageCursor;
                } while (cursor != null);
            }

            return positions;
        }

        // SharedSymbol left null (not the raw Symbol string, which is still set) - matches the shared
        // adapter's own behavior, which callers already have to handle: CopySyncCalculator.
        // SplitUsdtQuotedSymbol falls back to parsing the raw Symbol string exactly for this reason
        // ("SharedSymbol is not reliably populated by every exchange adapter for every call shape -
        // confirmed live for Bybit's GetPositionsAsync").
        private static SharedPosition ToSharedPosition(BybitPosition x) => new BybitSharedPosition(null!, x.Symbol, x.Quantity, x.UpdateTime)
        {
            UnrealizedPnl = x.UnrealizedPnl,
            LiquidationPrice = x.LiquidationPrice,
            AverageOpenPrice = x.AveragePrice,
            Leverage = x.Leverage,
            StopLossPrice = x.StopLoss,
            TakeProfitPrice = x.TakeProfit,
            PositionMode = x.PositionIdx == PositionIdx.OneWayMode ? SharedPositionMode.OneWay : SharedPositionMode.HedgeMode,
            PositionSide = x.Side == PositionSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long,
            RealizedPnl = x.RealizedPnl,
            TrailingStopDistance = x.TrailingStop
        };

        /// <summary>SharedPosition (CryptoExchange.Net.SharedApis) carries neither a realized-PnL nor a
        /// trailing-stop field at all - BybitPosition has both (cumRealisedPnl -&gt; RealizedPnl, trailingStop
        /// -&gt; TrailingStop) but the generic shared type has nowhere to put them. SharedPosition is a plain
        /// (non-sealed) record, so this subclass carries them through via BalancesController.GetRealizedPnl's
        /// own existing reflection-based lookup (which searches the position's own runtime type for a
        /// property named e.g. "RealizedPnl" - previously always failed since GetPositionsAsync's mapped
        /// result was always exactly SharedPosition, never a type that actually had one) - see
        /// GetTrailingStopDistance's identical convention for TrailingStopDistance.</summary>
        private sealed record BybitSharedPosition(SharedSymbol? SharedSymbolValue, string SymbolValue, decimal PositionSizeValue, DateTime? UpdateTimeValue)
            : SharedPosition(SharedSymbolValue, SymbolValue, PositionSizeValue, UpdateTimeValue)
        {
            public decimal? RealizedPnl { get; set; }
            public decimal? TrailingStopDistance { get; set; }
        }

        public async Task<HttpResult<string>> SetPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, decimal triggerPrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);
            var request = new SetTpSlRequest(symbol, positionSide, isTakeProfit ? SharedTpSlSide.TakeProfit : SharedTpSlSide.StopLoss, triggerPrice, BuildFuturesExchangeParameters(_account.Exchange))
            {
                PositionMode = positionMode
            };
            var result = await _client.SetFuturesTpSlAsync(_account.Exchange, request, ct);
            return new HttpResult<string>(result.Exchange, result.Data?.Id ?? string.Empty, result.Error);
        }

        /// <summary>Bybit Linear Futures has a genuine, exchange-managed Trailing Stop position attribute
        /// (activePrice + trailingStop, /v5/position/trading-stop - the same native endpoint
        /// SetPositionTpSlAsync's shared wrapper ultimately calls for plain TP/SL, just with two more
        /// parameters the shared CryptoExchange.Net.SharedApis abstraction doesn't expose) - no other exchange
        /// this app supports has an equivalent position-level concept (Bitget only has separate
        /// moving_plan/track_plan trigger orders, Bitunix has none at all), so callers must check this before
        /// calling SetNativeTrailingStopAsync and fall back to FuturesTrailingTpService's app-side polling
        /// emulation otherwise.</summary>
        public bool SupportsNativeTrailingStop => string.Equals(_account.Exchange, "Bybit", StringComparison.OrdinalIgnoreCase) && _tradingMode == TradingMode.PerpetualLinear;

        public async Task<HttpResult<string>> SetNativeTrailingStopAsync(string baseAsset, string quoteAsset, decimal? trailingDistance, decimal? activePrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            var bybitSymbol = $"{baseAsset}{quoteAsset}".ToUpperInvariant();
            // Same OneWay-vs-Hedge PositionIdx derivation as PlaceMarketOrderAsync's own native Bybit bypass -
            // this native trading-stop endpoint needs it explicitly, unlike SetPositionTpSlAsync's shared
            // wrapper, which derives it internally from SharedPositionMode/SharedPositionSide.
            var positionIdx = positionMode == SharedPositionMode.OneWay ? PositionIdx.OneWayMode : (positionSide == SharedPositionSide.Long ? PositionIdx.BuyHedgeMode : PositionIdx.SellHedgeMode);
            // trailingStop: 0 clears an existing trailing stop (Bybit's own convention, same as a 0/null
            // trigger price clearing plain TP/SL elsewhere) - both trailingDistance and activePrice are null
            // together for a clear, non-null together for a set (see IChildTradingClient's own doc comment).
            var result = await _client.Bybit.V5Api.Trading.SetTradingStopAsync(Category.Linear, bybitSymbol, positionIdx,
                trailingStop: trailingDistance ?? 0m, activePrice: activePrice, ct: ct);
            return new HttpResult<string>(result.Exchange, string.Empty, result.Error);
        }

        /// <summary>Generic CryptoExchange.Net.SharedApis.ILeverageRestClient path - both Bybit and Bitget
        /// implement it (confirmed via reflection against CryptoExchange.Net 11.2.1: Bybit.Net's
        /// BybitRestClientApi and Bitget.Net's BitgetRestClientFuturesApi), no exchange-specific bypass needed
        /// unlike GetPositionModeAsync's documented upstream bug.</summary>
        public async Task<HttpResult<decimal>> SetLeverageAsync(string baseAsset, string quoteAsset, decimal leverage, SharedPositionSide? positionSide, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);
            var request = new SetLeverageRequest(symbol, leverage, positionSide, exchangeParameters: BuildFuturesExchangeParameters(_account.Exchange));
            var result = await _client.SetLeverageAsync(_account.Exchange, request, ct);
            return new HttpResult<decimal>(result.Exchange, result.Data?.Leverage ?? leverage, result.Error);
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
            // Bybit's shared GetPositionModeAsync (CryptoExchange.Net.SharedApis, via Bybit.Net's own
            // adapter) queries positions with limit:1 and calls .Single() on the result - confirmed live
            // (reflected on the exact installed Bybit.Net 6.13.0 source): it throws "Sequence contains more
            // than one element" the moment the account already holds BOTH a Long and Short Hedge-mode
            // position for this symbol (reported live: MASKUSDT, Child already fully synced both sides
            // beforehand) - Bybit's API returns both rows regardless of that limit, an upstream SDK bug we
            // can't patch. Bypass the shared wrapper (same pattern as GetPositionMarginModesAsync/
            // PlaceMarketOrderAsync) and derive the mode ourselves: any returned row with a non-OneWay
            // PositionIdx means Hedge mode; an empty or all-OneWay result means OneWay. This is also why
            // GetPositionModeAsync is on the hot path for every automated copy action (ResolveOrderPositionSideAsync)
            // - the same crash would otherwise hit there for any symbol synced on both sides, not just a
            // manual sync.
            if (string.Equals(_account.Exchange, "Bybit", StringComparison.OrdinalIgnoreCase) && _tradingMode != TradingMode.Spot)
            {
                var bybitSymbol = $"{baseAsset}{quoteAsset}".ToUpperInvariant();
                var nativeResult = await _client.Bybit.V5Api.Trading.GetPositionsAsync(Category.Linear, symbol: bybitSymbol, ct: ct);
                return nativeResult.Success && nativeResult.Data.List.Any(x => x.PositionIdx != PositionIdx.OneWayMode)
                    ? SharedPositionMode.HedgeMode
                    : SharedPositionMode.OneWay;
            }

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
            if (_tradingMode == TradingMode.Spot)
                return new Dictionary<(string, SharedPositionSide), SharedMarginMode>();

            if (string.Equals(_account.Exchange, "Bybit", StringComparison.OrdinalIgnoreCase))
            {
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

            if (string.Equals(_account.Exchange, "Bitget", StringComparison.OrdinalIgnoreCase))
            {
                // Bitget-native, same reasoning as the Bybit branch above: margin mode isn't in the shared
                // SharedPosition model either. marginAsset passed null for "all margin assets", matching the
                // null-means-all convention Bybit's own settleAsset param uses elsewhere in this file.
                //
                // Wrapped in try/catch (unlike the Bybit branch above): confirmed live 2026-08-15 that this
                // call throws rather than returning an unsuccessful result once the Master actually holds an
                // open Bitget position (group "Bitget-Extreme" opening its first-ever live position,
                // NOTUSDT) - GetPositionsAsync/GetPositionsController.GetPositionsAsync has no try/catch of
                // its own, so an unhandled exception here took down the whole positions-dashboard request for
                // the group (empty/error table, not just a missing row), on top of Bitget.Net's already
                // known-flaky model deserialization elsewhere in this file (the balance assetList bug above).
                // Margin mode is purely a display enrichment - degrading to "unknown" for every symbol is far
                // better than losing the entire positions table (and with it, the only way to trigger a
                // manual sync) whenever this one native call has a bad day.
                try
                {
                    var result = await _client.Bitget.FuturesApiV2.Trading.GetPositionsAsync(BitgetProductTypeV2.UsdtFutures, marginAsset: null!, ct: ct);
                    if (!result.Success)
                        return new Dictionary<(string, SharedPositionSide), SharedMarginMode>();

                    var modes = new Dictionary<(string, SharedPositionSide), SharedMarginMode>();
                    foreach (var position in result.Data)
                    {
                        var side = position.PositionSide == Bitget.Net.Enums.V2.PositionSide.Short ? SharedPositionSide.Short : SharedPositionSide.Long;
                        modes[(position.Symbol.ToUpperInvariant(), side)] = position.MarginMode == Bitget.Net.Enums.V2.MarginMode.IsolatedMargin ? SharedMarginMode.Isolated : SharedMarginMode.Cross;
                    }
                    return modes;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SdkChildTradingClient: failed to fetch Bitget position margin modes for account {AccountId} - degrading to unknown margin mode instead of failing the whole positions request", _account.Id);
                    return new Dictionary<(string, SharedPositionSide), SharedMarginMode>();
                }
            }

            return new Dictionary<(string, SharedPositionSide), SharedMarginMode>();
        }

        /// <summary>
        /// Bybit-native call to the Unified Trading Account wallet-balance endpoint (same acceptable-bypass
        /// reasoning as GetPositionMarginModesAsync - this project is Bybit-only in practice). Used by
        /// EquityGuardService's percentage-of-equity loss threshold. Returns null for a non-Bybit account or
        /// if the call fails - callers must treat null as "can't evaluate the % trigger right now", not zero.
        /// </summary>
        public async Task<decimal?> GetTotalEquityAsync(CancellationToken ct)
            => (await GetAccountBalanceSummaryAsync(ct))?.Equity;

        /// <summary>
        /// Same Bybit-native Unified Trading Account wallet-balance call as GetTotalEquityAsync, exposing the
        /// rest of that single response's account-level totals (used by the Copytrading child dashboard) -
        /// deliberately one shared implementation rather than two separate REST calls for overlapping data.
        /// Null for a non-Bybit account or if the call fails, same "can't evaluate right now" contract.
        /// </summary>
        public async Task<ChildAccountBalanceSummary?> GetAccountBalanceSummaryAsync(CancellationToken ct)
        {
            if (string.Equals(_account.Exchange, "Bybit", StringComparison.OrdinalIgnoreCase))
            {
                var result = await _client.Bybit.V5Api.Account.GetBalancesAsync(AccountType.Unified, null, ct);
                if (!result.Success)
                {
                    _logger.LogWarning("Failed to get account balance summary for account {AccountId}: {Error}", _account.Id, result.Error?.Message);
                    return null;
                }

                var balance = result.Data.List.FirstOrDefault();
                if (balance == null)
                    return null;

                return new ChildAccountBalanceSummary(balance.TotalEquity, balance.TotalWalletBalance, balance.TotalAvailableBalance, balance.TotalPerpUnrealizedPnl);
            }

            if (string.Equals(_account.Exchange, "Bitget", StringComparison.OrdinalIgnoreCase))
            {
                // Bitget-native Futures balance call - no shared "account balance summary" concept exists,
                // same reasoning as the Bybit branch. UNVERIFIED LIVE: BitgetFuturesBalance has no single
                // field distinct from Equity for "wallet balance excluding unrealized PnL" the way Bybit's
                // TotalWalletBalance does - approximated here as Equity minus UnrealizedProfitAndLoss.
                // Confirm this actually matches Bitget's own account-overview wallet-balance figure before
                // trusting it for EquityGuardService's threshold math (see GetTotalEquityAsync).
                var result = await _client.Bitget.FuturesApiV2.Account.GetBalancesAsync(BitgetProductTypeV2.UsdtFutures, ct);
                if (!result.Success)
                {
                    // Bitget.Net's BitgetFuturesBalance model (confirmed still broken in v4.3.2, the latest
                    // available as of 2026-08-07) fails to deserialize the "assetList" field on accounts
                    // where it's populated (confirmed live: this Demo account's cross-asset-union balance -
                    // "assetList":[{"coin":"BTC","available":"0.5","balance":"0.5"}]) - the SDK types that
                    // field as List<string>, so every call against such an account throws a JSON conversion
                    // error before any of the balance figures we actually need can be read. The account-level
                    // figures (accountEquity/available/unrealizedPL) are present and well-formed in the same
                    // response regardless, so parse those three directly out of the raw JSON as a fallback
                    // instead of waiting on an upstream fix - needs OutputOriginalData enabled for Bitget
                    // (see Program.cs's AddCryptoClients call) to have a raw string to fall back to.
                    var fallback = TryParseBitgetBalanceFromRawJson(result.OriginalData);
                    if (fallback != null)
                        return fallback;

                    _logger.LogWarning("Failed to get account balance summary for account {AccountId}: {Error}", _account.Id, result.Error?.Message);
                    return null;
                }

                var balance = result.Data.FirstOrDefault();
                if (balance == null)
                    return null;

                var unrealizedPnl = balance.UnrealizedProfitAndLoss ?? 0m;
                return new ChildAccountBalanceSummary(balance.Equity, balance.Equity - unrealizedPnl, balance.Available, balance.UnrealizedProfitAndLoss);
            }

            return null;
        }

        private static ChildAccountBalanceSummary? TryParseBitgetBalanceFromRawJson(string? raw)
        {
            if (string.IsNullOrEmpty(raw))
                return null;

            try
            {
                using var doc = JsonDocument.Parse(raw);
                var entry = doc.RootElement.GetProperty("data")[0];
                var equity = decimal.Parse(entry.GetProperty("accountEquity").GetString()!, CultureInfo.InvariantCulture);
                var available = decimal.Parse(entry.GetProperty("available").GetString()!, CultureInfo.InvariantCulture);
                var unrealizedPnl = decimal.Parse(entry.GetProperty("unrealizedPL").GetString()!, CultureInfo.InvariantCulture);
                return new ChildAccountBalanceSummary(equity, equity - unrealizedPnl, available, unrealizedPnl);
            }
            catch
            {
                return null;
            }
        }

        public async Task<(IReadOnlyList<ClosedPnlEntry>? Items, string? NextCursor)> GetClosedPnlAsync(DateTime startTime, DateTime endTime, string? cursor, CancellationToken ct)
        {
            if (string.Equals(_account.Exchange, "Bybit", StringComparison.OrdinalIgnoreCase))
            {
                var result = await _client.Bybit.V5Api.Trading.GetClosedProfitLossAsync(Category.Linear, null, startTime, endTime, 100, cursor, ct);
                if (!result.Success)
                {
                    _logger.LogWarning("Failed to get closed PnL for account {AccountId}: {Error}", _account.Id, result.Error?.Message);
                    return (null, null);
                }

                _logger.LogInformation("GetClosedPnlAsync account {AccountId}: requested [{StartTime}, {EndTime}], cursor {Cursor} -> {Count} items, nextCursor {NextCursor}",
                    _account.Id, startTime, endTime, cursor, result.Data.List.Count(), result.Data.NextPageCursor);

                // BUG FIX (confirmed live: a real closed Long position showed as "Short"): Bybit's
                // /v5/position/closed-pnl is order-/execution-scoped, not position-scoped - x.Side is the side
                // of the CLOSING order, not the position's own entry side. A Long position (opened via Buy) is
                // closed via a Sell order, so x.Side reports Sell for it - the entry side is the OPPOSITE of
                // x.Side, not x.Side itself.
                var items = result.Data.List.Select(x => new ClosedPnlEntry(
                    x.OrderId,
                    x.Symbol,
                    x.Side == OrderSide.Buy ? SharedOrderSide.Sell : SharedOrderSide.Buy,
                    x.ClosedSize,
                    x.AverageEntryPrice,
                    x.AverageExitPrice,
                    x.ClosedPnl,
                    x.OpenFee,
                    x.CloseFee,
                    x.UpdateTime,
                    x.Leverage)).ToList();

                return (items, result.Data.NextPageCursor);
            }

            if (string.Equals(_account.Exchange, "Bitget", StringComparison.OrdinalIgnoreCase))
            {
                // Bitget-native closed-position history (FuturesApiV2.GetPositionHistoryAsync) - no shared
                // "closed PnL history" concept exists in CryptoExchange.Net at all, same as Bybit.
                //
                // CONFIRMED LIVE (2026-08-08, real Bitget Demo account, NEARUSDT/DOGEUSDT positions):
                // unlike Bybit (where the raw ClosedPnl field already matches Bybit's own dashboard, see the
                // comment on that branch above), Bitget's `ProfitAndLoss` is GROSS and does NOT match what
                // Bitget's own UI shows - `NetProfit` (ProfitAndLoss minus OpenFee/CloseFee/funding) does.
                // Reported live: our P&L table showed 6.024/3.339 for two trades where Bitget's own dashboard
                // showed 4.0873/2.5811 - exactly ProfitAndLoss vs NetProfit for the same two positions.
                // Using NetProfit here, not ProfitAndLoss.
                //
                // idLessThan pagination (Bitget's own descending-ID cursor, passed straight through as this
                // method's opaque `cursor` string) is still UNVERIFIED - unconfirmed whether repeatedly
                // calling with the returned EndId actually walks the full [startTime, endTime] range the same
                // way Bybit's NextPageCursor does, or whether Bitget's endpoint has its own version of Bybit's
                // silent-7-day-default quirk (see FuturesTradeSyncService's MaxQueryWindow comment).
                var result = await _client.Bitget.FuturesApiV2.Trading.GetPositionHistoryAsync(BitgetProductTypeV2.UsdtFutures, null, startTime, endTime, cursor, 100, ct);
                if (!result.Success)
                {
                    _logger.LogWarning("Failed to get closed PnL for account {AccountId}: {Error}", _account.Id, result.Error?.Message);
                    return (null, null);
                }

                _logger.LogInformation("GetClosedPnlAsync (Bitget) account {AccountId}: requested [{StartTime}, {EndTime}], cursor {Cursor} -> {Count} items, nextCursor {NextCursor}",
                    _account.Id, startTime, endTime, cursor, result.Data.Entries.Length, result.Data.EndId);

                // Bitget's closed-position history has no leverage field at all (confirmed live, see the
                // comment above) - the account/leverage endpoint (FuturesApiV2.Account.GetBalanceAsync, one
                // call per distinct symbol on THIS page) only reports the CURRENT configured leverage, not
                // what was actually used at the time each position closed. Best-effort and approximate:
                // wrong if leverage was changed for that symbol since the trade closed, but still far closer
                // to reality than assuming 1x (today's pre-fix behavior, via ROI% falling back to notional
                // when Leverage is null). Failures are swallowed per-symbol - a leverage lookup failing must
                // not break the whole closed-PnL fetch. Only CrossMarginLeverage is used, confirmed live
                // against real Cross-margin positions (NEARUSDT/DOGEUSDT, matched Bitget's own 5.08% ROI
                // display exactly) - Isolated-margin positions fall back to null/notional-only below,
                // IsolatedMarginLongLeverage/IsolatedMarginShortLeverage exist on the same model but are
                // unverified against a real Isolated position.
                var leverageBySymbol = new Dictionary<string, decimal?>(StringComparer.OrdinalIgnoreCase);
                foreach (var symbol in result.Data.Entries.Select(x => x.Symbol).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        var balanceResult = await _client.Bitget.FuturesApiV2.Account.GetBalanceAsync(BitgetProductTypeV2.UsdtFutures, symbol, "USDT", ct);
                        leverageBySymbol[symbol] = balanceResult.Success ? balanceResult.Data.CrossMarginLeverage : null;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "GetClosedPnlAsync (Bitget) account {AccountId}: failed to fetch leverage for symbol {Symbol}", _account.Id, symbol);
                        leverageBySymbol[symbol] = null;
                    }
                }

                var items = result.Data.Entries.Select(x => new ClosedPnlEntry(
                    x.PositionId,
                    x.Symbol,
                    x.Side == Bitget.Net.Enums.V2.PositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy,
                    x.CloseTotalPosition,
                    x.AverageOpenPrice,
                    x.AverageClosePrice,
                    x.NetProfit,
                    x.OpenFee,
                    x.CloseFee,
                    x.UpdateTime,
                    x.MarginMode == Bitget.Net.Enums.V2.MarginMode.IsolatedMargin ? null : leverageBySymbol.GetValueOrDefault(x.Symbol))).ToList();

                return (items, result.Data.EndId);
            }

            return (null, null);
        }

        public async Task<bool> TrySetHedgeModeAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            if (_tradingMode == TradingMode.Spot)
                return false;

            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);
            var result = await _client.SetPositionModeAsync(_account.Exchange, new SetPositionModeRequest(symbol, SharedPositionMode.HedgeMode, BuildFuturesExchangeParameters(_account.Exchange)), ct);
            return result.Success;
        }

        public async Task<decimal?> GetMaxMarketOrderQuantityAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            // Not exposed by CryptoExchange.Net's SharedApis SymbolRules at all (only min qty/notional/step) -
            // native lookup per exchange, same bypass pattern as GetPositionMarginModesAsync/PlaceMarketOrderAsync.
            if (_tradingMode == TradingMode.Spot)
                return null;

            if (string.Equals(_account.Exchange, "Bybit", StringComparison.OrdinalIgnoreCase))
            {
                var bybitSymbol = $"{baseAsset}{quoteAsset}".ToUpperInvariant();
                var result = await _client.Bybit.V5Api.ExchangeData.GetLinearInverseSymbolsAsync(Category.Linear, symbol: bybitSymbol, ct: ct);
                if (!result.Success || result.Data.List.Length == 0)
                    return null;

                // MaxMarketOrderQuantity, not the (often larger) MaxOrderQuantity that only applies to Limit
                // orders - Bybit gives Market orders a tighter, separate cap since they have no price protection
                // of their own beyond the slippage tolerance.
                return result.Data.List[0].LotSizeFilter?.MaxMarketOrderQuantity;
            }

            if (string.Equals(_account.Exchange, "Bitget", StringComparison.OrdinalIgnoreCase))
            {
                // Bitget-native contract lookup - MaxMarketOrderQuantity is a direct field here (no nested
                // lot-size filter like Bybit's), same reasoning otherwise. UNVERIFIED LIVE.
                var bitgetSymbol = $"{baseAsset}{quoteAsset}".ToUpperInvariant();
                var result = await _client.Bitget.FuturesApiV2.ExchangeData.GetContractsAsync(BitgetProductTypeV2.UsdtFutures, symbol: bitgetSymbol, ct: ct);
                if (!result.Success || result.Data.Length == 0)
                    return null;

                return result.Data[0].MaxMarketOrderQuantity;
            }

            return null;
        }

        public async Task<decimal?> GetLastPriceAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);

            if (_tradingMode == TradingMode.Spot)
            {
                var result = await _client.GetSpotTickerAsync(_account.Exchange, new GetTickerRequest(symbol), ct);
                return result.Success ? result.Data.LastPrice : null;
            }
            else
            {
                var result = await _client.GetFuturesTickerAsync(_account.Exchange, new GetTickerRequest(symbol), ct);
                return result.Success ? result.Data.LastPrice ?? result.Data.MarkPrice : null;
            }
        }

        public async Task<IReadOnlyDictionary<string, decimal>> GetLastPricesAsync(IReadOnlyList<(string BaseAsset, string QuoteAsset)> symbols, CancellationToken ct)
        {
            if (symbols.Count == 0)
                return new Dictionary<string, decimal>();

            var wanted = symbols.Select(x => $"{x.BaseAsset}{x.QuoteAsset}".ToUpperInvariant()).ToHashSet();

            // No per-symbol filter on the shared "all tickers" call - both Bybit and Bitget return every
            // symbol on the exchange in one request regardless, so filtering down to what's actually wanted
            // happens here rather than asking the exchange to (it can't).
            if (_tradingMode == TradingMode.Spot)
            {
                var result = await _client.GetSpotTickerAsync(_account.Exchange, new GetTickersRequest(_tradingMode), ct);
                if (!result.Success)
                    return new Dictionary<string, decimal>();

                return result.Data
                    .Where(x => wanted.Contains(x.Symbol.ToUpperInvariant()) && x.LastPrice != null)
                    .ToDictionary(x => x.Symbol, x => x.LastPrice!.Value, StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                var result = await _client.GetFuturesTickersAsync(_account.Exchange, new GetTickersRequest(_tradingMode), ct);
                if (!result.Success)
                    return new Dictionary<string, decimal>();

                return result.Data
                    .Where(x => wanted.Contains(x.Symbol.ToUpperInvariant()) && (x.LastPrice != null || x.MarkPrice != null))
                    .ToDictionary(x => x.Symbol, x => (x.LastPrice ?? x.MarkPrice)!.Value, StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Some exchanges (confirmed: Bybit) require either a Symbol or a SettleAsset exchange parameter
        /// when listing futures symbols without a specific symbol filter; Bitget instead requires its own
        /// ProductType parameter for that same call, and ADDITIONALLY a MarginAsset parameter for
        /// GetPositionsAsync specifically (confirmed live against a real Bitget Demo account: symbol rules
        /// only demanded ProductType; positions demanded both, rejecting ProductType-only with its own
        /// separate "MarginAsset... is missing" error) - sending both unconditionally on every Bitget call
        /// confirmed live to work for both cases with no side effect from the unused extra parameter on
        /// calls that don't need it. Every shared futures call (symbol rules, positions, open orders, TP/SL,
        /// position mode) previously failed outright while this always sent "SettleAsset" regardless of
        /// exchange - GetAllSymbolRulesAsync silently swallows that failure into an empty rule list
        /// (`if (!result.Success) return [];`), which VolumeCalculator.CalculateAsync then correctly rejects
        /// as SymbolNotTradable, so the practical symptom wasn't a crash, just every single Bitget Child copy
        /// attempt silently going nowhere. See SdkMasterEventSource's identical helper for the Master-side
        /// counterpart (same fix needed there for a Bitget Master). Still defaults to USDT for every
        /// parameter kind - wrong for a USDC-margined contract on an exchange that separates them, a
        /// pre-existing limitation this doesn't attempt to fix.
        /// </summary>
        private static ExchangeParameters BuildFuturesExchangeParameters(string exchange)
            => string.Equals(exchange, "Bitget", StringComparison.OrdinalIgnoreCase)
                ? new ExchangeParameters(new ExchangeParameter(exchange, "ProductType", "UsdtFutures"), new ExchangeParameter(exchange, "MarginAsset", "USDT"))
                : new ExchangeParameters(new ExchangeParameter(exchange, "SettleAsset", "USDT"));

        private static ChildOrderSnapshot ToSnapshot(string orderId, string? clientOrderId, SharedOrderStatus status, decimal? averagePrice, decimal? quantityFilled, SharedOrderType type, decimal? orderPrice, SharedOrderQuantity? orderQuantity, SharedSymbol? sharedSymbol)
            => new(orderId, clientOrderId, status, averagePrice, quantityFilled, type, orderPrice,
                orderQuantity?.QuantityInBaseAsset ?? orderQuantity?.QuantityInContracts ?? orderQuantity?.QuantityInQuoteAsset ?? 0m,
                sharedSymbol);
    }
}
