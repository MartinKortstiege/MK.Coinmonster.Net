using CryptoExchange.Net.Objects;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Translates a Master's asset-pair strings to whatever this user's own CopySymbolMapping rows say the
    /// underlying `inner` Child client's exchange actually calls that coin, and translates every response back
    /// the other way - so every existing Copytrading caller (which filters/compares using the Master's own
    /// asset strings) keeps working completely unmodified. See CopySymbolMapping's own doc comment for the
    /// full design rationale (per-user, per-exchange, not per-account/link).
    ///
    /// The mapping dictionary is loaded lazily (async, on first real use) and cached for this instance's own
    /// lifetime - matches the confirmed pattern that IChildTradingClientFactory.Create results are never
    /// reused beyond a single method call/sweep-iteration, so no cache invalidation is needed here.
    /// </summary>
    public class SymbolMappingChildTradingClient : IChildTradingClient
    {
        private readonly IChildTradingClient _inner;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly int _userId;
        private readonly string _childExchange;
        private readonly TradingMode _tradingMode;

        // "{MasterBase}{MasterQuote}" -> Child pair, and the reverse - both uppercased, matching the
        // codebase's own existing raw-symbol-string convention (SdkChildTradingClient, CopySyncCalculator).
        private Dictionary<string, (string BaseAsset, string QuoteAsset)>? _forward;
        private Dictionary<string, (string BaseAsset, string QuoteAsset)>? _reverse;

        public SymbolMappingChildTradingClient(IChildTradingClient inner, IDbContextFactory<TrackerContext> dbContextFactory, int userId, string childExchange, TradingMode tradingMode)
        {
            _inner = inner;
            _dbContextFactory = dbContextFactory;
            _userId = userId;
            _childExchange = childExchange;
            _tradingMode = tradingMode;
        }

        private static string Key(string baseAsset, string quoteAsset) => $"{baseAsset}{quoteAsset}".ToUpperInvariant();

        private async Task EnsureLoadedAsync(CancellationToken ct)
        {
            if (_forward != null)
                return;

            using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var rows = await db.CopySymbolMappings
                .Where(x => x.UserId == _userId && x.ChildExchange == _childExchange)
                .AsNoTracking()
                .ToListAsync(ct);

            _forward = rows.ToDictionary(x => Key(x.MasterBaseAsset, x.MasterQuoteAsset), x => (x.ChildBaseAsset, x.ChildQuoteAsset));
            _reverse = rows.ToDictionary(x => Key(x.ChildBaseAsset, x.ChildQuoteAsset), x => (x.MasterBaseAsset, x.MasterQuoteAsset));
        }

        private async Task<(string BaseAsset, string QuoteAsset)> ToChildAsync(string masterBaseAsset, string masterQuoteAsset, CancellationToken ct)
        {
            await EnsureLoadedAsync(ct);
            return _forward!.TryGetValue(Key(masterBaseAsset, masterQuoteAsset), out var mapped) ? mapped : (masterBaseAsset, masterQuoteAsset);
        }

        public async Task<IReadOnlyList<SymbolRules>> GetAllSymbolRulesAsync(CancellationToken ct)
        {
            var rules = await _inner.GetAllSymbolRulesAsync(ct);
            if (rules.Count == 0)
                return rules;

            await EnsureLoadedAsync(ct);
            if (_reverse!.Count == 0)
                return rules;

            var result = new List<SymbolRules>(rules.Count);
            foreach (var rule in rules)
            {
                if (_reverse.TryGetValue(Key(rule.BaseAsset, rule.QuoteAsset), out var master))
                    result.Add(rule with { BaseAsset = master.BaseAsset, QuoteAsset = master.QuoteAsset });
                else
                    result.Add(rule);
            }
            return result;
        }

        public async Task<HttpResult<string>> PlaceMarketOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, string clientOrderId, decimal? referencePrice, bool reduceOnly, SharedPositionSide? positionSide, CancellationToken ct, decimal? slippageTolerancePct = null)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            return await _inner.PlaceMarketOrderAsync(childBase, childQuote, side, quantity, clientOrderId, referencePrice, reduceOnly, positionSide, ct, slippageTolerancePct);
        }

        public async Task<HttpResult<string>> PlaceLimitOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, decimal price, string clientOrderId, SharedPositionSide? positionSide, CancellationToken ct)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            return await _inner.PlaceLimitOrderAsync(childBase, childQuote, side, quantity, price, clientOrderId, positionSide, ct);
        }

        public async Task<ChildOrderSnapshot?> GetOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            var order = await _inner.GetOrderAsync(childBase, childQuote, orderId, ct);
            // The caller already knows the Master's own asset pair (its own input argument) - stamp it
            // directly rather than reverse-looking-up. ChildOrderSnapshot carries no raw Symbol string to
            // match against, only an optionally-populated SharedSymbol.
            return order == null ? null : order with { SharedSymbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset) };
        }

        public async Task<IReadOnlyList<ChildOrderSnapshot>> GetOpenOrdersAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            var orders = await _inner.GetOpenOrdersAsync(childBase, childQuote, ct);
            return orders.Select(x => x with { SharedSymbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset) }).ToList();
        }

        public async Task<IReadOnlyList<ChildOrderSnapshot>> GetAllOpenOrdersAsync(CancellationToken ct)
        {
            var orders = await _inner.GetAllOpenOrdersAsync(ct);
            if (orders.Count == 0)
                return orders;

            await EnsureLoadedAsync(ct);
            if (_reverse!.Count == 0)
                return orders;

            var result = new List<ChildOrderSnapshot>(orders.Count);
            foreach (var order in orders)
            {
                if (order.SharedSymbol != null && _reverse.TryGetValue(Key(order.SharedSymbol.BaseAsset, order.SharedSymbol.QuoteAsset), out var master))
                    result.Add(order with { SharedSymbol = order.SharedSymbol with { BaseAsset = master.BaseAsset, QuoteAsset = master.QuoteAsset } });
                else
                    result.Add(order);
            }
            return result;
        }

        public async Task<bool> CancelOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            return await _inner.CancelOrderAsync(childBase, childQuote, orderId, ct);
        }

        public async Task<IReadOnlyList<SharedPosition>> GetPositionsAsync(CancellationToken ct)
        {
            var positions = await _inner.GetPositionsAsync(ct);
            if (positions.Count == 0)
                return positions;

            await EnsureLoadedAsync(ct);
            if (_reverse!.Count == 0)
                return positions;

            var result = new List<SharedPosition>(positions.Count);
            foreach (var position in positions)
            {
                // Matched on the raw Symbol string, NOT SharedSymbol - SharedSymbol is not reliably populated
                // on GetPositionsAsync results (left null by design for Bybit's native position path, see
                // SdkChildTradingClient.ToSharedPosition's own doc comment) - the raw Symbol is always set.
                if (!_reverse.TryGetValue(position.Symbol.ToUpperInvariant(), out var master))
                {
                    result.Add(position);
                    continue;
                }
                var masterSymbol = $"{master.BaseAsset}{master.QuoteAsset}".ToUpperInvariant();
                result.Add(position with { Symbol = masterSymbol, SharedSymbol = new SharedSymbol(position.SharedSymbol?.TradingMode ?? _tradingMode, master.BaseAsset, master.QuoteAsset) });
            }
            return result;
        }

        public async Task<HttpResult<string>> SetPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, decimal triggerPrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            return await _inner.SetPositionTpSlAsync(childBase, childQuote, isTakeProfit, triggerPrice, positionMode, positionSide, ct);
        }

        public async Task<bool> CancelPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            return await _inner.CancelPositionTpSlAsync(childBase, childQuote, isTakeProfit, positionMode, positionSide, ct);
        }

        public bool SupportsNativeTrailingStop => _inner.SupportsNativeTrailingStop;

        public async Task<HttpResult<string>> SetNativeTrailingStopAsync(string baseAsset, string quoteAsset, decimal? trailingDistance, decimal? activePrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            return await _inner.SetNativeTrailingStopAsync(childBase, childQuote, trailingDistance, activePrice, positionMode, positionSide, ct);
        }

        public async Task<SharedPositionMode> GetPositionModeAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            return await _inner.GetPositionModeAsync(childBase, childQuote, ct);
        }

        public async Task<IReadOnlyDictionary<(string Symbol, SharedPositionSide Side), SharedMarginMode>> GetPositionMarginModesAsync(CancellationToken ct)
        {
            var modes = await _inner.GetPositionMarginModesAsync(ct);
            if (modes.Count == 0)
                return modes;

            await EnsureLoadedAsync(ct);
            if (_reverse!.Count == 0)
                return modes;

            // Not a record - keys are an immutable tuple, so the dictionary must be rebuilt key-by-key rather
            // than rewritten in place. Display-only data (see IChildTradingClient's own doc comment on this
            // member), never used for order placement/sizing.
            var result = new Dictionary<(string Symbol, SharedPositionSide Side), SharedMarginMode>();
            foreach (var (key, value) in modes)
            {
                var symbol = _reverse.TryGetValue(key.Symbol.ToUpperInvariant(), out var master)
                    ? $"{master.BaseAsset}{master.QuoteAsset}".ToUpperInvariant()
                    : key.Symbol;
                result[(symbol, key.Side)] = value;
            }
            return result;
        }

        public async Task<decimal?> GetLastPriceAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            return await _inner.GetLastPriceAsync(childBase, childQuote, ct);
        }

        public async Task<IReadOnlyDictionary<string, decimal>> GetLastPricesAsync(IReadOnlyList<(string BaseAsset, string QuoteAsset)> symbols, CancellationToken ct)
        {
            if (symbols.Count == 0)
                return new Dictionary<string, decimal>();

            var childSymbols = new List<(string BaseAsset, string QuoteAsset)>(symbols.Count);
            foreach (var (baseAsset, quoteAsset) in symbols)
                childSymbols.Add(await ToChildAsync(baseAsset, quoteAsset, ct));

            var childPrices = await _inner.GetLastPricesAsync(childSymbols, ct);
            if (childPrices.Count == 0)
                return childPrices;

            await EnsureLoadedAsync(ct);
            if (_reverse!.Count == 0)
                return childPrices;

            var result = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var (childSymbol, price) in childPrices)
            {
                var masterSymbol = _reverse.TryGetValue(childSymbol.ToUpperInvariant(), out var master)
                    ? $"{master.BaseAsset}{master.QuoteAsset}".ToUpperInvariant()
                    : childSymbol;
                result[masterSymbol] = price;
            }
            return result;
        }

        public async Task<bool> TrySetHedgeModeAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            return await _inner.TrySetHedgeModeAsync(childBase, childQuote, ct);
        }

        public async Task<decimal?> GetMaxMarketOrderQuantityAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            return await _inner.GetMaxMarketOrderQuantityAsync(childBase, childQuote, ct);
        }

        // No asset name involved in any of these three - pure pass-through.
        public Task<decimal?> GetTotalEquityAsync(CancellationToken ct) => _inner.GetTotalEquityAsync(ct);

        public Task<ChildAccountBalanceSummary?> GetAccountBalanceSummaryAsync(CancellationToken ct) => _inner.GetAccountBalanceSummaryAsync(ct);

        public Task<(IReadOnlyList<ClosedPnlEntry>? Items, string? NextCursor)> GetClosedPnlAsync(DateTime startTime, DateTime endTime, string? cursor, CancellationToken ct)
            => _inner.GetClosedPnlAsync(startTime, endTime, cursor, ct);

        public async Task<HttpResult<decimal>> SetLeverageAsync(string baseAsset, string quoteAsset, decimal leverage, SharedPositionSide? positionSide, CancellationToken ct)
        {
            var (childBase, childQuote) = await ToChildAsync(baseAsset, quoteAsset, ct);
            return await _inner.SetLeverageAsync(childBase, childQuote, leverage, positionSide, ct);
        }
    }
}
