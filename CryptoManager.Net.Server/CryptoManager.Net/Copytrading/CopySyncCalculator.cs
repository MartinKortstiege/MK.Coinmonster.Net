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
        {
            if (position.SharedSymbol != null)
                return (position.SharedSymbol.BaseAsset, position.SharedSymbol.QuoteAsset);

            const string quoteAsset = "USDT";
            return position.Symbol.EndsWith(quoteAsset, StringComparison.OrdinalIgnoreCase)
                ? (position.Symbol[..^quoteAsset.Length], quoteAsset)
                : (string.Empty, string.Empty);
        }

        /// <summary>Direction-aware "is this price better" - Long: lower is better, Short: higher is better.</summary>
        public static bool IsBetterPrice(decimal candidate, decimal reference, SharedPositionSide side) =>
            side == SharedPositionSide.Short ? candidate > reference : candidate < reference;

        /// <summary>
        /// CopyLinkRecoveryMode.Automatic's price-improvement rule (see that enum's doc comment) - shared by
        /// CopyTradeExecutor.EvaluateAutomaticRecoveryAsync (reacting to a live Master entry-fill event,
        /// candidatePrice = that fill's price) and PositionReconciliationService (opportunistically
        /// re-checking a divergence discovered via position polling - no live fill price to react to there,
        /// a live ticker price is used as candidatePrice instead). Never enlarges into a worse average -
        /// returns false (not favorable) whenever there isn't enough information to be sure.
        /// </summary>
        public static bool IsAutomaticRecoveryFavorable(decimal candidatePrice, decimal masterQty, decimal factor, decimal? masterAveragePrice, SharedPosition? childPosition, SharedPositionSide side)
        {
            if (childPosition == null || childPosition.PositionSize == 0)
                return masterAveragePrice is > 0 && IsBetterPrice(candidatePrice, masterAveragePrice.Value, side);

            if (childPosition.AverageOpenPrice is not > 0)
                return false;

            var desiredChildQty = masterQty * factor;
            var gapQty = desiredChildQty - childPosition.PositionSize;
            if (gapQty <= 0m)
                return false; // Already at or above target size - nothing to catch up

            var blendedAvg = (childPosition.PositionSize * childPosition.AverageOpenPrice.Value + gapQty * candidatePrice) / (childPosition.PositionSize + gapQty);
            return IsBetterPrice(blendedAvg, childPosition.AverageOpenPrice.Value, side);
        }
    }
}
