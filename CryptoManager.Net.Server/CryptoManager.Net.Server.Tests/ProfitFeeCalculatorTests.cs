using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests
{
    public class ProfitFeeCalculatorTests
    {
        [Test]
        public void Apply_NullFeePct_ReturnsUnchanged()
        {
            Assert.That(ProfitFeeCalculator.Apply(100m, null), Is.EqualTo(100m));
        }

        [Test]
        public void Apply_ZeroFeePct_ReturnsUnchanged()
        {
            Assert.That(ProfitFeeCalculator.Apply(100m, 0m), Is.EqualTo(100m));
        }

        [Test]
        public void Apply_PositivePnl_ReducedByExactPercentage()
        {
            Assert.That(ProfitFeeCalculator.Apply(100m, 20m), Is.EqualTo(80m));
        }

        [Test]
        public void Apply_NegativePnl_UnchangedRegardlessOfFeePct()
        {
            Assert.That(ProfitFeeCalculator.Apply(-50m, 20m), Is.EqualTo(-50m));
        }

        [Test]
        public void Apply_ExactlyZeroPnl_UnchangedRegardlessOfFeePct()
        {
            Assert.That(ProfitFeeCalculator.Apply(0m, 20m), Is.EqualTo(0m));
        }

        [Test]
        public void Apply_HundredPercentFee_ReducesGainToZero_NeverNegative()
        {
            Assert.That(ProfitFeeCalculator.Apply(100m, 100m), Is.EqualTo(0m));
        }

        [Test]
        public void Apply_PerTradeBeforeSum_DiffersFromApplyingToFinalSum()
        {
            // Correctness-critical invariant called out in the class's own doc comment: applying the fee to
            // each trade before summing must NOT equal applying it to the pre-summed total whenever a gain
            // and a loss are mixed together.
            decimal[] trades = [100m, -50m];
            var perTradeThenSum = trades.Sum(x => ProfitFeeCalculator.Apply(x, 20m));
            var sumThenFeeIfPositive = ProfitFeeCalculator.Apply(trades.Sum(), 20m);

            Assert.That(perTradeThenSum, Is.EqualTo(30m)); // 80 - 50
            Assert.That(sumThenFeeIfPositive, Is.EqualTo(40m)); // 50 * 0.8
            Assert.That(perTradeThenSum, Is.Not.EqualTo(sumThenFeeIfPositive));
        }
    }
}
