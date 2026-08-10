using CryptoExchange.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace CryptoManager.Net.Copytrading
{
    public enum VolumeRejectCode
    {
        MinOrderSize,
        QuoteMismatch,
        SymbolNotTradable
    }

    public record VolumeResult(decimal? ChildQty, VolumeRejectCode? RejectCode);

    /// <summary>
    /// Rounds a Master quantity (x Factor) onto the Child exchange's symbol trading rules. The local
    /// ExchangeSymbol DB table can't be used here — it's Spot-only (no futures symbol pipeline exists in
    /// this repo) and its PriceStep column is silently never populated by SymbolsProcessService. Instead
    /// this maintains its own short-lived live-fetched cache, per exchange+trading-mode (one API call
    /// populates the whole symbol table for that exchange, mirroring SymbolPublishService's own pattern).
    /// Registered as a singleton — the cache must be shared across all groups/links/events.
    /// </summary>
    public class VolumeCalculator
    {
        private readonly TimeSpan _cacheTtl;
        private readonly ConcurrentDictionary<string, (DateTime FetchedAt, IReadOnlyList<SymbolRules> Rules)> _cache = new();
        private readonly ILogger<VolumeCalculator> _logger;

        public VolumeCalculator(IConfiguration configuration, ILogger<VolumeCalculator> logger)
        {
            _cacheTtl = TimeSpan.FromMinutes(configuration.GetValue<int?>("Copytrading:SymbolRulesCacheTtlMinutes") ?? 10);
            _logger = logger;
        }

        public async Task<VolumeResult> CalculateAsync(IChildTradingClient client, string cacheKey, string masterBaseAsset, string masterQuoteAsset, decimal masterQty, decimal factor, decimal referencePrice, CancellationToken ct)
        {
            var rules = await GetRulesAsync(client, cacheKey, ct);

            var match = rules.FirstOrDefault(x => x.BaseAsset.Equals(masterBaseAsset, StringComparison.OrdinalIgnoreCase) && x.QuoteAsset.Equals(masterQuoteAsset, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                var baseExists = rules.Any(x => x.BaseAsset.Equals(masterBaseAsset, StringComparison.OrdinalIgnoreCase));
                return new VolumeResult(null, baseExists ? VolumeRejectCode.QuoteMismatch : VolumeRejectCode.SymbolNotTradable);
            }

            if (!match.Trading)
                return new VolumeResult(null, VolumeRejectCode.SymbolNotTradable);

            var raw = masterQty * factor;
            var rounded = ExchangeHelpers.ApplyRules(raw, match.QuantityDecimals, match.QuantityStep);

            // Unconditional, regardless of whether MinTradeQuantity/MinNotionalValue are populated - confirmed
            // live against Bitget: an exchange whose rules fetch degrades to an empty/incomplete match (or,
            // like Bitunix, simply never provides MinNotionalValue at all) previously let a quantity that
            // rounded down to exactly 0 slip through as a "successful" VolumeResult, since both Min-checks
            // below are skipped entirely when their corresponding field is null. That produced real,
            // "successfully" Copied CopyTrade rows with ChildQty=0 - a zero-quantity order silently accepted
            // instead of rejected. A rounded quantity of zero is never valid on any exchange regardless of
            // what its own MinTradeQuantity/MinNotionalValue happen to report.
            if (rounded <= 0m)
                return new VolumeResult(null, VolumeRejectCode.MinOrderSize);

            if (match.MinTradeQuantity.HasValue && rounded < match.MinTradeQuantity.Value)
                return new VolumeResult(null, VolumeRejectCode.MinOrderSize);

            if (match.MinNotionalValue.HasValue && rounded * referencePrice < match.MinNotionalValue.Value)
                return new VolumeResult(null, VolumeRejectCode.MinOrderSize);

            return new VolumeResult(rounded, null);
        }

        /// <summary>
        /// Rounds a raw quantity to the Child symbol's step/decimals without any of CalculateAsync's
        /// MinOrderSize/MinNotionalValue reject checks - those are meant for opening a brand new position,
        /// not for a partial close (CopyTradeExecutor.HandleExitFilledAsync), where a small remaining amount
        /// must still be reducible even if it wouldn't have qualified as a fresh entry. Falls back to the
        /// raw (unrounded) quantity if no matching rule is found - shouldn't normally happen since the
        /// original entry already succeeded with a match for this same symbol, but a manual sync
        /// (CopyTradeExecutor.SyncChildToMasterAsync) can be the very first order ever placed for a symbol,
        /// so this fallback CAN be reached there for real (confirmed live: a transient GetAllSymbolRulesAsync
        /// failure sent Bitget an unrounded quantity, "40017 Parameter verification failed size") - logged
        /// here so a future occurrence is diagnosable without needing a server-log/DB forensic session.
        /// </summary>
        public async Task<decimal> RoundToSymbolStepAsync(IChildTradingClient client, string cacheKey, string baseAsset, string quoteAsset, decimal quantity, CancellationToken ct)
        {
            var rules = await GetRulesAsync(client, cacheKey, ct);
            var match = rules.FirstOrDefault(x => x.BaseAsset.Equals(baseAsset, StringComparison.OrdinalIgnoreCase) && x.QuoteAsset.Equals(quoteAsset, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                _logger.LogWarning("VolumeCalculator: RoundToSymbolStepAsync found no symbol rule for {Base}/{Quote} (cacheKey={CacheKey}, {RuleCount} rules loaded) - sending unrounded quantity {Quantity}",
                    baseAsset, quoteAsset, cacheKey, rules.Count, quantity);
                return quantity;
            }

            return ExchangeHelpers.ApplyRules(quantity, match.QuantityDecimals, match.QuantityStep);
        }

        /// <summary>
        /// Rounds a computed TP/SL trigger price to the Child symbol's own price precision before it's sent
        /// to the exchange. Needed because CopyTradeExecutor only ever *computes* a TP/SL price via plain
        /// decimal percentage math (e.g. childEntryPrice * (1 + pct/100)) - C# decimal arithmetic preserves
        /// the combined scale of its operands rather than normalizing to the symbol's real precision, so a
        /// 5-decimal entry price can easily produce a 7+-decimal result. Confirmed live against Bitget
        /// (2026-08-09): rejected with "[40808] ... checkBDScale error" for exactly this reason - Bybit
        /// either rounds/tolerates this server-side or the symbols exercised so far happened not to trip it,
        /// but nothing in this app was ever actually rounding to the exchange's real precision.
        ///
        /// Deliberately rounds via PriceDecimals (Math.Round), NOT PriceStep/AdjustValueStep like quantity
        /// rounding does - confirmed live that PriceStep is unreliable for Bitget specifically: its raw API
        /// reports price precision as two separate fields, `pricePlace` (decimal count, e.g. 5) and
        /// `priceEndStep` (a *multiplier* on the smallest unit, e.g. 1 - real tick = priceEndStep × 10^
        /// -pricePlace = 0.00001), but SharedFuturesSymbol.PriceStep came back as the raw uncombined
        /// `priceEndStep` value (1) instead of the combined tick size. Rounding DOGEUSDT's ~0.074 price down
        /// to the nearest multiple of a step of "1" floors it straight to 0, which Bitget then rejects with a
        /// *different* error ("43011 triggerPrice <= 0") - confirmed live, this was the actual next failure
        /// after switching from checkBDScale. PriceDecimals maps cleanly 1:1 from `pricePlace` with no
        /// multiplication step to get wrong, so it doesn't share this failure mode. Falls back to the raw
        /// price if no matching rule/PriceDecimals is found (e.g. the Simulator client, which populates
        /// neither) - same graceful-degradation contract RoundToSymbolStepAsync already has for quantity.
        /// </summary>
        public async Task<decimal> RoundPriceToSymbolStepAsync(IChildTradingClient client, string cacheKey, string baseAsset, string quoteAsset, decimal price, CancellationToken ct)
        {
            var rules = await GetRulesAsync(client, cacheKey, ct);
            var match = rules.FirstOrDefault(x => x.BaseAsset.Equals(baseAsset, StringComparison.OrdinalIgnoreCase) && x.QuoteAsset.Equals(quoteAsset, StringComparison.OrdinalIgnoreCase));
            if (match?.PriceDecimals == null)
                return price;

            return Math.Round(price, match.PriceDecimals.Value);
        }

        private async Task<IReadOnlyList<SymbolRules>> GetRulesAsync(IChildTradingClient client, string cacheKey, CancellationToken ct)
        {
            if (_cache.TryGetValue(cacheKey, out var cached) && DateTime.UtcNow - cached.FetchedAt < _cacheTtl)
                return cached.Rules;

            var rules = await client.GetAllSymbolRulesAsync(ct);
            _cache[cacheKey] = (DateTime.UtcNow, rules);
            return rules;
        }
    }
}
