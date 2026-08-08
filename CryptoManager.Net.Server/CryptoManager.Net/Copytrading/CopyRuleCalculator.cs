using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Pure math for CopyLink's optional per-link copy-rules (MinProfitRatePct/MinProfitAmount/MaxSlPct -
    /// see RuleEvaluator for how these combine into an accept/reject decision, and
    /// doc/Feature Copytrading/FEATURE_Copytrading_Userstories.md US-5/US-6 for the original rule
    /// definitions this mirrors exactly). Direction-aware throughout (Long: TP above/SL below entry, Short:
    /// TP below/SL above entry) - same posture as CopySyncCalculator.IsBetterPrice/SignedQty.
    /// </summary>
    public static class CopyRuleCalculator
    {
        /// <summary>Expected profit % at the given TP, relative to entry price - positive means profitable in the trade's own direction.</summary>
        public static decimal ProfitRatePct(decimal entryPrice, decimal tpPrice, SharedPositionSide side) =>
            (side == SharedPositionSide.Short ? entryPrice - tpPrice : tpPrice - entryPrice) / entryPrice * 100m;

        /// <summary>Expected absolute profit (quote currency) at the given TP and child quantity.</summary>
        public static decimal ProfitAmount(decimal entryPrice, decimal tpPrice, SharedPositionSide side, decimal childQty) =>
            ProfitRatePct(entryPrice, tpPrice, side) / 100m * entryPrice * childQty;

        /// <summary>Risk % at the given SL, relative to entry price - positive means a real loss-limiting stop in the trade's own direction (a SL sitting past break-even yields a negative, "safer than flat" risk).</summary>
        public static decimal RiskPct(decimal entryPrice, decimal slPrice, SharedPositionSide side) =>
            (side == SharedPositionSide.Short ? slPrice - entryPrice : entryPrice - slPrice) / entryPrice * 100m;

        /// <summary>Returns desiredSlPrice unchanged if it's already within maxSlPct risk of entryPrice,
        /// otherwise the price at exactly maxSlPct risk (direction-aware) - only ever caps toward less risk,
        /// never widens a tighter SL. Used both by RuleEvaluator's entry-time check (implicitly, via
        /// RiskPct) and CopyTradeExecutor.HandleTpSlEventAsync's ongoing cap when the Master later moves its
        /// own SL further away.</summary>
        public static decimal CapSlPrice(decimal entryPrice, decimal desiredSlPrice, decimal maxSlPct, SharedPositionSide side)
        {
            if (RiskPct(entryPrice, desiredSlPrice, side) <= maxSlPct)
                return desiredSlPrice;

            var maxRiskFraction = maxSlPct / 100m;
            return side == SharedPositionSide.Short
                ? entryPrice * (1 + maxRiskFraction)
                : entryPrice * (1 - maxRiskFraction);
        }
    }
}
