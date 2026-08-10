using CryptoManager.Net.Copytrading;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class CopyOrderIdsTests
    {
        [TestCase(CopyOrderTag.Entry)]
        [TestCase(CopyOrderTag.TakeProfit)]
        [TestCase(CopyOrderTag.StopLoss)]
        [TestCase(CopyOrderTag.Exit)]
        public void BuildAndTryParse_RoundTrips(CopyOrderTag tag)
        {
            var clientOrderId = CopyOrderIds.Build(42, tag, 7);

            var parsed = CopyOrderIds.TryParse(clientOrderId, out var linkId, out var parsedTag, out var n);

            Assert.That(parsed, Is.True);
            Assert.That(linkId, Is.EqualTo(42));
            Assert.That(parsedTag, Is.EqualTo(tag));
            Assert.That(n, Is.EqualTo(7));
        }

        [Test]
        public void IsOwnedBy_MatchingLink_ReturnsTrue()
        {
            var clientOrderId = CopyOrderIds.Build(42, CopyOrderTag.Entry, 1);
            Assert.That(CopyOrderIds.IsOwnedBy(clientOrderId, 42), Is.True);
        }

        [Test]
        public void IsOwnedBy_DoesNotConfuseLinkIdPrefixes()
        {
            // Hex encoding avoids the ambiguity a naive decimal/short encoding would have (e.g. "1" being
            // a prefix of "256"). Link 1 -> "00000001", link 256 -> "00000100" - no shared prefix collision.
            var clientOrderId = CopyOrderIds.Build(1, CopyOrderTag.Entry, 1);
            Assert.That(CopyOrderIds.IsOwnedBy(clientOrderId, 256), Is.False);
        }

        [Test]
        public void IsOwnedBy_DifferentLink_ReturnsFalse()
        {
            var clientOrderId = CopyOrderIds.Build(42, CopyOrderTag.Entry, 1);
            Assert.That(CopyOrderIds.IsOwnedBy(clientOrderId, 43), Is.False);
        }

        [Test]
        public void Build_MaxIntTradeId_StaysUnderExchangeLengthLimit()
        {
            var clientOrderId = CopyOrderIds.Build(int.MaxValue, CopyOrderTag.TakeProfit, int.MaxValue);

            Assert.That(clientOrderId.Length, Is.LessThanOrEqualTo(32));
        }

        [TestCase("MKO-abc")]
        [TestCase("garbage")]
        [TestCase("")]
        [TestCase(null)]
        [TestCase("CPY-0000000Z-E1")] // non-hex link id
        [TestCase("CPY-00000001E1")] // missing dash
        [TestCase("CPY-00000001-ZZ1")] // unknown tag
        public void TryParse_RejectsMalformedInput(string? clientOrderId)
        {
            var result = CopyOrderIds.TryParse(clientOrderId, out _, out _, out _);
            Assert.That(result, Is.False);
        }
    }
}
