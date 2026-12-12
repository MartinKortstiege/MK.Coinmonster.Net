using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Shared factor-normalized "is the Child roughly Master*Factor" check - used both by
    /// PositionReconciliationService's background CopyLink.RequiresManualSync flagging and by
    /// CopyController's live positions view, so the threshold only ever lives in one place.
    /// </summary>
    public static class CopySyncCalculator
    {
        public const decimal SyncThresholdPct = 0.02m;

        /// <summary>
        /// Signed quantities (positive = Long, negative = Short — see SignedQty) so a single comparison
        /// catches both magnitude drift AND a Child sitting on the wrong side entirely (e.g. Long while the
        /// Master is Short — exactly the bug this signed representation exists to catch, since a magnitude-only
        /// comparison of two unsigned quantities can't tell the difference between "matches" and "mirror image
        /// on the opposite side").
        /// </summary>
        public static bool IsInSync(decimal signedMasterQty, decimal factor, decimal signedChildQty)
        {
            var desiredChildQty = signedMasterQty * factor;
            if (desiredChildQty == 0m)
                return signedChildQty == 0m;

            var divergencePct = Math.Abs(signedChildQty - desiredChildQty) / Math.Abs(desiredChildQty);
            return divergencePct <= SyncThresholdPct;
        }

        /// <summary>Positive for Long, negative for Short — lets magnitude-only comparisons (IsInSync, delta sizing) work unchanged for both sides at once instead of needing separate side-aware branches everywhere.</summary>
        public static decimal SignedQty(decimal qty, SharedPositionSide side) => side == SharedPositionSide.Short ? -qty : qty;

        /// <summary>
        /// SharedPosition.SharedSymbol is not reliably populated by every exchange adapter for every call
        /// shape - confirmed live for Bybit's GetPositionsAsync (empty BaseAsset/QuoteAsset ended up on a
        /// bootstrapped CopyTrade, which then made every downstream order/position call for that trade fail
        /// with "symbol invalid"/"missing symbol or settleCoin", since SdkChildTradingClient builds its own
        /// SharedSymbol straight from those two fields). Falls back to splitting the combined Symbol string
        /// using this project's existing single-quote-asset assumption (SettleAsset hardcoded to "USDT"
        /// everywhere - see Program.cs and IMPROVEMENTS.md) - not a general-purpose symbol parser, only
        /// correct as long as that assumption holds.
        /// </summary>
        public static (string BaseAsset, string QuoteAsset) SplitUsdtQuotedSymbol(SharedPosition position)
            => position.SharedSymbol != null
                ? (position.SharedSymbol.BaseAsset, position.SharedSymbol.QuoteAsset)
                : SplitUsdtQuotedSymbol(position.Symbol);

        /// <summary>Same "USDT"-suffix-split convention as the SharedPosition overload, for a caller that only
        /// has the raw combined symbol string on hand (e.g. a route parameter) and no SharedPosition/
        /// SharedSymbol to prefer instead.</summary>
        public static (string BaseAsset, string QuoteAsset) SplitUsdtQuotedSymbol(string symbol)
        {
            const string quoteAsset = "USDT";
            return symbol.EndsWith(quoteAsset, StringComparison.OrdinalIgnoreCase)
                ? (symbol[..^quoteAsset.Length], quoteAsset)
                : (string.Empty, string.Empty);
        }

        /// <summary>Direction-aware "is this price better" - Long: lower is better, Short: higher is better.</summary>
        public static bool IsBetterPrice(decimal candidate, decimal reference, SharedPositionSide side) =>
            side == SharedPositionSide.Short ? candidate > reference : candidate < reference;

        /// <summary>Direction-aware "is this price no worse than `toleratedWorsePct` off the reference" -
        /// generalizes IsBetterPrice (toleratedWorsePct=0 accepts an equal price too, everything strictly
        /// better still passes; a positive tolerance additionally accepts a price up to that percentage worse).
        /// Long: reference*(1+tolerance) is the worst acceptable candidate. Short: reference*(1-tolerance).</summary>
        private static bool IsWithinTolerance(decimal candidate, decimal reference, SharedPositionSide side, decimal toleratedWorsePct) =>
            side == SharedPositionSide.Short
                ? candidate >= reference * (1 - toleratedWorsePct / 100m)
                : candidate <= reference * (1 + toleratedWorsePct / 100m);

        /// <summary>Age-based relaxation of IsAutomaticRecoveryFavorable's price bar: linearly ramps from 0%
        /// tolerance right when a link is first flagged out of sync up to `maxTolerancePct` over
        /// `rampDuration`, capped at `maxTolerancePct` beyond that - a link stuck waiting for a price that may
        /// never come back eventually gets a real chance to recover instead of waiting forever. `since=null`
        /// (RequiresManualSync currently false, or not yet re-flagged since the last EF migration) and a
        /// non-positive elapsed time (clock drift, or the flag was *just* set) both yield 0% - identical to
        /// today's behavior before this tolerance existed.</summary>
        public static decimal ComputeAutoRecoveryTolerancePct(DateTime? requiresManualSyncSince, DateTime now, decimal maxTolerancePct, TimeSpan rampDuration)
        {
            if (requiresManualSyncSince == null || maxTolerancePct <= 0m || rampDuration <= TimeSpan.Zero)
                return 0m;

            var elapsedHours = (decimal)(now - requiresManualSyncSince.Value).TotalHours;
            if (elapsedHours <= 0m)
                return 0m;

            return Math.Min(maxTolerancePct, maxTolerancePct * elapsedHours / (decimal)rampDuration.TotalHours);
        }

        /// <summary>
        /// CopyLinkRecoveryMode.Automatic's price-improvement rule (see that enum's doc comment) - shared by
        /// CopyTradeExecutor.EvaluateAutomaticRecoveryAsync (reacting to a live Master entry-fill event,
        /// candidatePrice = that fill's price) and PositionReconciliationService (opportunistically
        /// re-checking a divergence discovered via position polling - no live fill price to react to there,
        /// a live ticker price is used as candidatePrice instead). Never enlarges into a worse average -
        /// returns false (not favorable) whenever there isn't enough information to be sure.
        /// `toleratedWorsePct` (see ComputeAutoRecoveryTolerancePct) defaults to 0 - a price that's exactly
        /// as good as the reference, but never worse, unless the caller explicitly allows some slack.
        /// </summary>
        public static bool IsAutomaticRecoveryFavorable(decimal candidatePrice, decimal masterQty, decimal factor, decimal? masterAveragePrice, SharedPosition? childPosition, SharedPositionSide side, decimal toleratedWorsePct = 0m)
        {
            if (childPosition == null || childPosition.PositionSize == 0)
                return masterAveragePrice is > 0 && IsWithinTolerance(candidatePrice, masterAveragePrice.Value, side, toleratedWorsePct);

            if (childPosition.AverageOpenPrice is not > 0)
                return false;

            var desiredChildQty = masterQty * factor;
            var gapQty = desiredChildQty - childPosition.PositionSize;
            if (gapQty <= 0m)
                return false; // Already at or above target size - nothing to catch up

            var blendedAvg = (childPosition.PositionSize * childPosition.AverageOpenPrice.Value + gapQty * candidatePrice) / (childPosition.PositionSize + gapQty);
            return IsWithinTolerance(blendedAvg, childPosition.AverageOpenPrice.Value, side, toleratedWorsePct);
        }
    }
}
