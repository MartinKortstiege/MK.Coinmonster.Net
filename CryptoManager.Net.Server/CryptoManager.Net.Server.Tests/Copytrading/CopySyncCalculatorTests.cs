using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class CopySyncCalculatorTests
    {
        [Test]
        public void SignedQty_Long_StaysPositive()
        {
            Assert.That(CopySyncCalculator.SignedQty(1.5m, SharedPositionSide.Long), Is.EqualTo(1.5m));
        }

        [Test]
        public void SignedQty_Short_BecomesNegative()
        {
            Assert.That(CopySyncCalculator.SignedQty(1.5m, SharedPositionSide.Short), Is.EqualTo(-1.5m));
        }

        [Test]
        public void IsInSync_BothLongMatchingMagnitude_True()
        {
            Assert.That(CopySyncCalculator.IsInSync(1m, 1.0m, 1m), Is.True);
        }

        [Test]
        public void IsInSync_BothShortMatchingMagnitude_True()
        {
            Assert.That(CopySyncCalculator.IsInSync(-1m, 1.0m, -1m), Is.True);
        }

        [Test]
        public void IsInSync_MasterShortChildLong_SameMagnitude_False()
        {
            // The exact reported bug's live symptom: matching magnitude but opposite side must NOT read as in sync.
            Assert.That(CopySyncCalculator.IsInSync(-1m, 1.0m, 1m), Is.False);
        }

        [Test]
        public void IsInSync_MasterFlatChildFlat_True()
        {
            Assert.That(CopySyncCalculator.IsInSync(0m, 1.0m, 0m), Is.True);
        }

        [Test]
        public void IsInSync_MasterShortWithFactor_ChildMatchesScaledShort_True()
        {
            Assert.That(CopySyncCalculator.IsInSync(-2m, 0.5m, -1m), Is.True);
        }

        // --- ComputeAutoRecoveryTolerancePct ---

        [Test]
        public void ComputeAutoRecoveryTolerancePct_SinceIsNull_ReturnsZero()
        {
            var pct = CopySyncCalculator.ComputeAutoRecoveryTolerancePct(null, DateTime.UtcNow, maxTolerancePct: 2.0m, rampDuration: TimeSpan.FromHours(24));
            Assert.That(pct, Is.EqualTo(0m));
        }

        [Test]
        public void ComputeAutoRecoveryTolerancePct_JustFlagged_ReturnsZero()
        {
            var now = DateTime.UtcNow;
            var pct = CopySyncCalculator.ComputeAutoRecoveryTolerancePct(now, now, maxTolerancePct: 2.0m, rampDuration: TimeSpan.FromHours(24));
            Assert.That(pct, Is.EqualTo(0m));
        }

        [Test]
        public void ComputeAutoRecoveryTolerancePct_HalfwayThroughRamp_ReturnsHalfMax()
        {
            var now = DateTime.UtcNow;
            var since = now.AddHours(-12);
            var pct = CopySyncCalculator.ComputeAutoRecoveryTolerancePct(since, now, maxTolerancePct: 2.0m, rampDuration: TimeSpan.FromHours(24));
            Assert.That(pct, Is.EqualTo(1.0m));
        }

        [Test]
        public void ComputeAutoRecoveryTolerancePct_PastRampDuration_CapsAtMax()
        {
            var now = DateTime.UtcNow;
            var since = now.AddDays(-10); // far beyond the 24h ramp
            var pct = CopySyncCalculator.ComputeAutoRecoveryTolerancePct(since, now, maxTolerancePct: 2.0m, rampDuration: TimeSpan.FromHours(24));
            Assert.That(pct, Is.EqualTo(2.0m));
        }

        [Test]
        public void ComputeAutoRecoveryTolerancePct_SinceInTheFuture_ClockDrift_ReturnsZero()
        {
            var now = DateTime.UtcNow;
            var since = now.AddMinutes(5); // "since" after "now" - must never go negative
            var pct = CopySyncCalculator.ComputeAutoRecoveryTolerancePct(since, now, maxTolerancePct: 2.0m, rampDuration: TimeSpan.FromHours(24));
            Assert.That(pct, Is.EqualTo(0m));
        }

        [Test]
        public void ComputeAutoRecoveryTolerancePct_MaxTolerancePctIsZero_ReturnsZeroRegardlessOfAge()
        {
            var pct = CopySyncCalculator.ComputeAutoRecoveryTolerancePct(DateTime.UtcNow.AddDays(-5), DateTime.UtcNow, maxTolerancePct: 0m, rampDuration: TimeSpan.FromHours(24));
            Assert.That(pct, Is.EqualTo(0m));
        }

        // --- IsAutomaticRecoveryFavorable with toleratedWorsePct ---

        [Test]
        public void IsAutomaticRecoveryFavorable_ChildFlat_ZeroTolerance_EqualPriceNowPasses()
        {
            // Boundary change vs. the old strict IsBetterPrice: an exactly-equal price was never really the
            // scenario the safety rule targeted (only a worse price was) - deliberate, see CopySyncCalculator's
            // own doc comment on IsWithinTolerance.
            var favorable = CopySyncCalculator.IsAutomaticRecoveryFavorable(candidatePrice: 50000m, masterQty: 1m, factor: 1m, masterAveragePrice: 50000m, childPosition: null, side: SharedPositionSide.Long, toleratedWorsePct: 0m);
            Assert.That(favorable, Is.True);
        }

        [Test]
        public void IsAutomaticRecoveryFavorable_ChildFlat_ZeroTolerance_WorsePriceStillRejected()
        {
            var favorable = CopySyncCalculator.IsAutomaticRecoveryFavorable(candidatePrice: 50100m, masterQty: 1m, factor: 1m, masterAveragePrice: 50000m, childPosition: null, side: SharedPositionSide.Long, toleratedWorsePct: 0m);
            Assert.That(favorable, Is.False);
        }

        [Test]
        public void IsAutomaticRecoveryFavorable_ChildFlat_PriceWithinTolerance_Passes()
        {
            // 50100 is 0.2% worse than the Master's 50000 Long entry - within a 1% tolerance.
            var favorable = CopySyncCalculator.IsAutomaticRecoveryFavorable(candidatePrice: 50100m, masterQty: 1m, factor: 1m, masterAveragePrice: 50000m, childPosition: null, side: SharedPositionSide.Long, toleratedWorsePct: 1.0m);
            Assert.That(favorable, Is.True);
        }

        [Test]
        public void IsAutomaticRecoveryFavorable_ChildFlat_PriceBeyondTolerance_StillRejected()
        {
            // 51000 is 2% worse than 50000 - beyond a 1% tolerance, must still wait.
            var favorable = CopySyncCalculator.IsAutomaticRecoveryFavorable(candidatePrice: 51000m, masterQty: 1m, factor: 1m, masterAveragePrice: 50000m, childPosition: null, side: SharedPositionSide.Long, toleratedWorsePct: 1.0m);
            Assert.That(favorable, Is.False);
        }

        [Test]
        public void IsAutomaticRecoveryFavorable_ShortSide_PriceWithinTolerance_Passes()
        {
            // Short: a lower candidate is worse - 49500 is 1% below the Master's 50000 Short entry, within a 2% tolerance.
            var favorable = CopySyncCalculator.IsAutomaticRecoveryFavorable(candidatePrice: 49500m, masterQty: 1m, factor: 1m, masterAveragePrice: 50000m, childPosition: null, side: SharedPositionSide.Short, toleratedWorsePct: 2.0m);
            Assert.That(favorable, Is.True);
        }
    }
}
