using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class CopyRuleCalculatorTests
    {
        [Test]
        public void ProfitRatePct_Long_TpAboveEntry_Positive()
        {
            // Entry 100, TP 110 -> 10% profit.
            Assert.That(CopyRuleCalculator.ProfitRatePct(100m, 110m, SharedPositionSide.Long), Is.EqualTo(10m));
        }

        [Test]
        public void ProfitRatePct_Short_TpBelowEntry_Positive()
        {
            // Entry 100, TP 90 -> 10% profit for a Short.
            Assert.That(CopyRuleCalculator.ProfitRatePct(100m, 90m, SharedPositionSide.Short), Is.EqualTo(10m));
        }

        [Test]
        public void ProfitRatePct_Long_TpBelowEntry_Negative()
        {
            Assert.That(CopyRuleCalculator.ProfitRatePct(100m, 95m, SharedPositionSide.Long), Is.EqualTo(-5m));
        }

        [Test]
        public void ProfitAmount_Long_MatchesRateTimesEntryTimesQty()
        {
            // 10% of 100 entry * 2 qty = 20.
            Assert.That(CopyRuleCalculator.ProfitAmount(100m, 110m, SharedPositionSide.Long, 2m), Is.EqualTo(20m));
        }

        [Test]
        public void ProfitAmount_Short_MatchesRateTimesEntryTimesQty()
        {
            Assert.That(CopyRuleCalculator.ProfitAmount(100m, 90m, SharedPositionSide.Short, 2m), Is.EqualTo(20m));
        }

        [Test]
        public void RiskPct_Long_SlBelowEntry_Positive()
        {
            // Entry 100, SL 95 -> 5% risk.
            Assert.That(CopyRuleCalculator.RiskPct(100m, 95m, SharedPositionSide.Long), Is.EqualTo(5m));
        }

        [Test]
        public void RiskPct_Short_SlAboveEntry_Positive()
        {
            Assert.That(CopyRuleCalculator.RiskPct(100m, 105m, SharedPositionSide.Short), Is.EqualTo(5m));
        }

        [Test]
        public void RiskPct_Long_SlPastBreakEven_Negative()
        {
            // A SL sitting above entry for a Long is safer than flat - negative risk, never a violation.
            Assert.That(CopyRuleCalculator.RiskPct(100m, 102m, SharedPositionSide.Long), Is.EqualTo(-2m));
        }

        [Test]
        public void CapSlPrice_Long_WithinCap_ReturnsUnchanged()
        {
            // 5% risk, cap 10% - unchanged.
            var result = CopyRuleCalculator.CapSlPrice(100m, 95m, 10m, SharedPositionSide.Long);
            Assert.That(result, Is.EqualTo(95m));
        }

        [Test]
        public void CapSlPrice_Long_ExceedsCap_ReturnsCappedPrice()
        {
            // 15% risk (SL=85), cap 10% -> capped to 90.
            var result = CopyRuleCalculator.CapSlPrice(100m, 85m, 10m, SharedPositionSide.Long);
            Assert.That(result, Is.EqualTo(90m));
        }

        [Test]
        public void CapSlPrice_Short_ExceedsCap_ReturnsCappedPrice()
        {
            // 15% risk (SL=115), cap 10% -> capped to 110.
            var result = CopyRuleCalculator.CapSlPrice(100m, 115m, 10m, SharedPositionSide.Short);
            Assert.That(result, Is.EqualTo(110m));
        }

        [Test]
        public void CapSlPrice_ExactlyAtCap_ReturnsUnchanged()
        {
            // Exactly at the threshold must pass (not be treated as exceeding it) - matches
            // RuleEvaluator's own "exactly at threshold passes" convention.
            var result = CopyRuleCalculator.CapSlPrice(100m, 90m, 10m, SharedPositionSide.Long);
            Assert.That(result, Is.EqualTo(90m));
        }
    }
}
