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
    }
}
