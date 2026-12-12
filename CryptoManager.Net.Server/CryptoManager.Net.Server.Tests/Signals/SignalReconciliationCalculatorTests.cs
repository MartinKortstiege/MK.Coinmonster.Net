using CryptoManager.Net.Signals;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Signals
{
    public class SignalReconciliationCalculatorTests
    {
        [Test]
        public void Classify_NoChildPosition_ReturnsBookkeepingClosed()
        {
            var status = SignalReconciliationCalculator.Classify(childPositionExists: false, expectedTp: 110m, actualTp: 110m, expectedSl: 90m, actualSl: 90m);
            Assert.That(status, Is.EqualTo(SignalReconciliationStatus.BookkeepingClosed));
        }

        [Test]
        public void Classify_NoChildPosition_IgnoresTpSlMismatch()
        {
            // Once the Child position is gone there's nothing left to compare TP/SL against - BookkeepingClosed
            // always wins regardless of what expected/actual carry.
            var status = SignalReconciliationCalculator.Classify(childPositionExists: false, expectedTp: 110m, actualTp: null, expectedSl: null, actualSl: 80m);
            Assert.That(status, Is.EqualTo(SignalReconciliationStatus.BookkeepingClosed));
        }

        [Test]
        public void Classify_ChildPositionExists_TpSlMatchExactly_ReturnsInSync()
        {
            var status = SignalReconciliationCalculator.Classify(childPositionExists: true, expectedTp: 110m, actualTp: 110m, expectedSl: 90m, actualSl: 90m);
            Assert.That(status, Is.EqualTo(SignalReconciliationStatus.InSync));
        }

        [Test]
        public void Classify_ChildPositionExists_BothSidesNull_ReturnsInSync()
        {
            var status = SignalReconciliationCalculator.Classify(childPositionExists: true, expectedTp: null, actualTp: null, expectedSl: null, actualSl: null);
            Assert.That(status, Is.EqualTo(SignalReconciliationStatus.InSync));
        }

        [Test]
        public void Classify_ChildPositionExists_ActualZeroTreatedAsUnset_ReturnsInSync()
        {
            // Bybit convention: 0 means "no TP/SL set", same normalization as PositionReconciliationService.
            var status = SignalReconciliationCalculator.Classify(childPositionExists: true, expectedTp: null, actualTp: 0m, expectedSl: null, actualSl: 0m);
            Assert.That(status, Is.EqualTo(SignalReconciliationStatus.InSync));
        }

        [Test]
        public void Classify_ChildPositionExists_WithinTolerance_ReturnsInSync()
        {
            // 0.05% off - inside the 0.1% tolerance band.
            var status = SignalReconciliationCalculator.Classify(childPositionExists: true, expectedTp: 100m, actualTp: 100.05m, expectedSl: 90m, actualSl: 90m);
            Assert.That(status, Is.EqualTo(SignalReconciliationStatus.InSync));
        }

        [Test]
        public void Classify_ChildPositionExists_TpBeyondTolerance_ReturnsDiverged()
        {
            var status = SignalReconciliationCalculator.Classify(childPositionExists: true, expectedTp: 100m, actualTp: 102m, expectedSl: 90m, actualSl: 90m);
            Assert.That(status, Is.EqualTo(SignalReconciliationStatus.Diverged));
        }

        [Test]
        public void Classify_ChildPositionExists_SlBeyondTolerance_ReturnsDiverged()
        {
            var status = SignalReconciliationCalculator.Classify(childPositionExists: true, expectedTp: 100m, actualTp: 100m, expectedSl: 90m, actualSl: 85m);
            Assert.That(status, Is.EqualTo(SignalReconciliationStatus.Diverged));
        }

        [Test]
        public void Classify_ChildPositionExists_ExpectedSetButActualMissing_ReturnsDiverged()
        {
            var status = SignalReconciliationCalculator.Classify(childPositionExists: true, expectedTp: 100m, actualTp: null, expectedSl: null, actualSl: null);
            Assert.That(status, Is.EqualTo(SignalReconciliationStatus.Diverged));
        }

        [Test]
        public void Classify_ChildPositionExists_ExpectedMissingButActualSet_ReturnsDiverged()
        {
            // Expected has none (Master-equivalent concept doesn't apply here, but a stale live TP the row
            // doesn't know about is still a real divergence worth flagging).
            var status = SignalReconciliationCalculator.Classify(childPositionExists: true, expectedTp: null, actualTp: 105m, expectedSl: null, actualSl: null);
            Assert.That(status, Is.EqualTo(SignalReconciliationStatus.Diverged));
        }
    }
}
