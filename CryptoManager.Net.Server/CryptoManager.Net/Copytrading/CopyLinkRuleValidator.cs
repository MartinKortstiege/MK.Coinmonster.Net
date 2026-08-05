using CryptoManager.Net.Models.Response;

namespace CryptoManager.Net.Copytrading
{
    public static class CopyLinkRuleValidator
    {
        public static ApiError? ValidateFactor(decimal factor)
        {
            return factor <= 0 ? ApiErrors.InvalidFactor : null;
        }

        public static ApiError? ValidateOptionalRules(decimal? minProfitRatePct, decimal? minProfitAmount, decimal? maxSlPct, decimal? trailingSlPct)
        {
            if (minProfitRatePct <= 0 || minProfitAmount <= 0 || maxSlPct <= 0 || trailingSlPct <= 0)
                return ApiErrors.InvalidRuleValue;

            return null;
        }

        public static ApiError? ValidateEquityGuard(decimal? maxLossPct, decimal? maxLossAbs)
        {
            if (maxLossPct <= 0 || maxLossAbs <= 0)
                return ApiErrors.InvalidRuleValue;

            return null;
        }

        public static ApiError? ValidateDefaultTpSl(decimal? defaultTpPct, decimal? defaultSlPct)
        {
            if (defaultTpPct <= 0 || defaultSlPct <= 0)
                return ApiErrors.InvalidRuleValue;

            return null;
        }

        public static ApiError? ValidateMaxLeverage(decimal? maxLeverage)
        {
            return maxLeverage <= 0 ? ApiErrors.InvalidRuleValue : null;
        }
    }
}
