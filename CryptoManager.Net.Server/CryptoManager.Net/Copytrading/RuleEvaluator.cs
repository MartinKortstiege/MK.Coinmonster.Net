using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>Machine-readable reason a CopyLink's optional copy-rules rejected an entry - persisted as
    /// CopyTrade.RejectReasonCode (via ToString(), same convention every other reject reason in
    /// CopyTradeExecutor already uses) and used by CopyTradeExecutor.ForceCopyRejectedTradeAsync to
    /// recognize which rejections are eligible for a manual Force-Copy override.</summary>
    public enum RuleCode
    {
        MinProfitRateNotMet,
        MinProfitAmountNotMet,
        MaxSlExceeded
    }

    /// <summary>
    /// Evaluates a CopyLink's optional per-link copy-rules (see doc/Feature Copytrading/
    /// FEATURE_Copytrading_Userstories.md US-5) against a Master entry's own TP/SL at the moment of copying.
    /// All rules are optional and independent - a link with none configured always passes (today's
    /// unconditional-copy behavior, unchanged). Missing TP while a profit rule is set, or missing SL while
    /// MaxSlPct is set, is itself a violation (the rule can't be evaluated, so it can't be satisfied) - per
    /// the userstories' explicit "Fehlt dem Master-Trade ein TP/SL... Ablehnung" rule.
    /// </summary>
    public static class RuleEvaluator
    {
        /// <summary>Returns the first violated rule (evaluation order: MinProfitRatePct, MinProfitAmount,
        /// MaxSlPct), or null if every configured rule passes (including "no rules configured at all").
        /// approxChildQty is the pre-rounding Master*Factor estimate - the real VolumeCalculator-rounded
        /// quantity isn't computed until later in the caller, and isn't needed for a threshold check.</summary>
        public static RuleCode? Evaluate(CopyLink link, SharedPositionSide side, decimal entryPrice, decimal? masterTp, decimal? masterSl, decimal approxChildQty)
        {
            if (link.MinProfitRatePct != null)
            {
                if (masterTp is not > 0)
                    return RuleCode.MinProfitRateNotMet;
                if (CopyRuleCalculator.ProfitRatePct(entryPrice, masterTp.Value, side) < link.MinProfitRatePct.Value)
                    return RuleCode.MinProfitRateNotMet;
            }

            if (link.MinProfitAmount != null)
            {
                if (masterTp is not > 0)
                    return RuleCode.MinProfitAmountNotMet;
                if (CopyRuleCalculator.ProfitAmount(entryPrice, masterTp.Value, side, approxChildQty) < link.MinProfitAmount.Value)
                    return RuleCode.MinProfitAmountNotMet;
            }

            if (link.MaxSlPct != null)
            {
                if (masterSl is not > 0)
                    return RuleCode.MaxSlExceeded;
                if (CopyRuleCalculator.RiskPct(entryPrice, masterSl.Value, side) > link.MaxSlPct.Value)
                    return RuleCode.MaxSlExceeded;
            }

            return null;
        }
    }
}
