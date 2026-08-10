using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Models;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class RuleEvaluatorTests
    {
        private static CopyLink Link(decimal? minProfitRatePct = null, decimal? minProfitAmount = null, decimal? maxSlPct = null) =>
            new CopyLink { MinProfitRatePct = minProfitRatePct, MinProfitAmount = minProfitAmount, MaxSlPct = maxSlPct };

        [Test]
        public void Evaluate_NoRulesConfigured_AlwaysPasses()
        {
            var result = RuleEvaluator.Evaluate(Link(), SharedPositionSide.Long, entryPrice: 100m, masterTp: null, masterSl: null, approxChildQty: 1m);
            Assert.That(result, Is.Null);
        }

        [Test]
        public void Evaluate_MinProfitRatePct_TpMeetsThreshold_Passes()
        {
            var result = RuleEvaluator.Evaluate(Link(minProfitRatePct: 5m), SharedPositionSide.Long, entryPrice: 100m, masterTp: 110m, masterSl: null, approxChildQty: 1m);
            Assert.That(result, Is.Null);
        }

        [Test]
        public void Evaluate_MinProfitRatePct_TpBelowThreshold_Rejects()
        {
            // 3% profit, threshold 5% -> reject.
            var result = RuleEvaluator.Evaluate(Link(minProfitRatePct: 5m), SharedPositionSide.Long, entryPrice: 100m, masterTp: 103m, masterSl: null, approxChildQty: 1m);
            Assert.That(result, Is.EqualTo(RuleCode.MinProfitRateNotMet));
        }

        [Test]
        public void Evaluate_MinProfitRatePct_ExactlyAtThreshold_Passes()
        {
            var result = RuleEvaluator.Evaluate(Link(minProfitRatePct: 5m), SharedPositionSide.Long, entryPrice: 100m, masterTp: 105m, masterSl: null, approxChildQty: 1m);
            Assert.That(result, Is.Null);
        }

        [Test]
        public void Evaluate_MinProfitRatePct_MasterHasNoTp_Rejects()
        {
            var result = RuleEvaluator.Evaluate(Link(minProfitRatePct: 5m), SharedPositionSide.Long, entryPrice: 100m, masterTp: null, masterSl: null, approxChildQty: 1m);
            Assert.That(result, Is.EqualTo(RuleCode.MinProfitRateNotMet));
        }

        [Test]
        public void Evaluate_MinProfitAmount_BelowThreshold_Rejects()
        {
            // Profit = 5% of 100 * 2 qty = 10, threshold 20 -> reject.
            var result = RuleEvaluator.Evaluate(Link(minProfitAmount: 20m), SharedPositionSide.Long, entryPrice: 100m, masterTp: 105m, masterSl: null, approxChildQty: 2m);
            Assert.That(result, Is.EqualTo(RuleCode.MinProfitAmountNotMet));
        }

        [Test]
        public void Evaluate_MinProfitAmount_MeetsThreshold_Passes()
        {
            // Profit = 10% of 100 * 2 qty = 20, threshold 20 -> passes (exactly at threshold).
            var result = RuleEvaluator.Evaluate(Link(minProfitAmount: 20m), SharedPositionSide.Long, entryPrice: 100m, masterTp: 110m, masterSl: null, approxChildQty: 2m);
            Assert.That(result, Is.Null);
        }

        [Test]
        public void Evaluate_MinProfitAmount_MasterHasNoTp_Rejects()
        {
            var result = RuleEvaluator.Evaluate(Link(minProfitAmount: 20m), SharedPositionSide.Long, entryPrice: 100m, masterTp: null, masterSl: null, approxChildQty: 2m);
            Assert.That(result, Is.EqualTo(RuleCode.MinProfitAmountNotMet));
        }

        [Test]
        public void Evaluate_MaxSlPct_WithinLimit_Passes()
        {
            var result = RuleEvaluator.Evaluate(Link(maxSlPct: 10m), SharedPositionSide.Long, entryPrice: 100m, masterTp: null, masterSl: 95m, approxChildQty: 1m);
            Assert.That(result, Is.Null);
        }

        [Test]
        public void Evaluate_MaxSlPct_ExceedsLimit_Rejects()
        {
            // 15% risk, threshold 10% -> reject.
            var result = RuleEvaluator.Evaluate(Link(maxSlPct: 10m), SharedPositionSide.Long, entryPrice: 100m, masterTp: null, masterSl: 85m, approxChildQty: 1m);
            Assert.That(result, Is.EqualTo(RuleCode.MaxSlExceeded));
        }

        [Test]
        public void Evaluate_MaxSlPct_ExactlyAtThreshold_Passes()
        {
            var result = RuleEvaluator.Evaluate(Link(maxSlPct: 10m), SharedPositionSide.Long, entryPrice: 100m, masterTp: null, masterSl: 90m, approxChildQty: 1m);
            Assert.That(result, Is.Null);
        }

        [Test]
        public void Evaluate_MaxSlPct_MasterHasNoSl_Rejects()
        {
            var result = RuleEvaluator.Evaluate(Link(maxSlPct: 10m), SharedPositionSide.Long, entryPrice: 100m, masterTp: null, masterSl: null, approxChildQty: 1m);
            Assert.That(result, Is.EqualTo(RuleCode.MaxSlExceeded));
        }

        [Test]
        public void Evaluate_MultipleRulesConfigured_FirstViolationWins()
        {
            // MinProfitRatePct fails first (evaluation order) even though MaxSlPct would also fail.
            var link = Link(minProfitRatePct: 20m, maxSlPct: 5m);
            var result = RuleEvaluator.Evaluate(link, SharedPositionSide.Long, entryPrice: 100m, masterTp: 105m, masterSl: 85m, approxChildQty: 1m);
            Assert.That(result, Is.EqualTo(RuleCode.MinProfitRateNotMet));
        }

        [Test]
        public void Evaluate_MultipleRulesConfigured_AllPass_ReturnsNull()
        {
            var link = Link(minProfitRatePct: 5m, minProfitAmount: 3m, maxSlPct: 10m);
            var result = RuleEvaluator.Evaluate(link, SharedPositionSide.Short, entryPrice: 100m, masterTp: 90m, masterSl: 105m, approxChildQty: 1m);
            Assert.That(result, Is.Null);
        }
    }
}
