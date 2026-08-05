using CryptoExchange.Net;
using Microsoft.Extensions.Configuration;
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

        public VolumeCalculator(IConfiguration configuration)
        {
            _cacheTtl = TimeSpan.FromMinutes(configuration.GetValue<int?>("Copytrading:SymbolRulesCacheTtlMinutes") ?? 10);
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
        /// original entry already succeeded with a match for this same symbol.
        /// </summary>
        public async Task<decimal> RoundToSymbolStepAsync(IChildTradingClient client, string cacheKey, string baseAsset, string quoteAsset, decimal quantity, CancellationToken ct)
        {
            var rules = await GetRulesAsync(client, cacheKey, ct);
            var match = rules.FirstOrDefault(x => x.BaseAsset.Equals(baseAsset, StringComparison.OrdinalIgnoreCase) && x.QuoteAsset.Equals(quoteAsset, StringComparison.OrdinalIgnoreCase));
            if (match == null)
                return quantity;

            return ExchangeHelpers.ApplyRules(quantity, match.QuantityDecimals, match.QuantityStep);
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
