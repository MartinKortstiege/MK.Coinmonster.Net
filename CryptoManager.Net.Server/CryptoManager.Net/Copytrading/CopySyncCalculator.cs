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
    }
}
