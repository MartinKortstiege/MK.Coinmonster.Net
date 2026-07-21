using CryptoManager.Net.Copytrading;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class CopyLinkRuleValidatorTests
    {
        [TestCase(0)]
        [TestCase(-1)]
        public void ValidateFactor_ZeroOrNegative_Rejects(decimal factor)
        {
            var result = CopyLinkRuleValidator.ValidateFactor(factor);

            Assert.That(result, Is.Not.Null);
        }

        [Test]
        public void ValidateFactor_Positive_Passes()
        {
            var result = CopyLinkRuleValidator.ValidateFactor(1.5m);

            Assert.That(result, Is.Null);
        }

        [Test]
        public void ValidateOptionalRules_AllNull_Passes()
        {
            var result = CopyLinkRuleValidator.ValidateOptionalRules(null, null, null, null);

            Assert.That(result, Is.Null);
        }

        [Test]
        public void ValidateOptionalRules_AllPositive_Passes()
        {
            var result = CopyLinkRuleValidator.ValidateOptionalRules(1m, 10m, 5m, 2m);

            Assert.That(result, Is.Null);
        }

        [Test]
        public void ValidateOptionalRules_MinProfitRateZero_Rejects()
        {
            var result = CopyLinkRuleValidator.ValidateOptionalRules(0m, null, null, null);

            Assert.That(result, Is.Not.Null);
        }

        [Test]
        public void ValidateOptionalRules_MinProfitAmountNegative_Rejects()
        {
            var result = CopyLinkRuleValidator.ValidateOptionalRules(null, -5m, null, null);

            Assert.That(result, Is.Not.Null);
        }

        [Test]
        public void ValidateOptionalRules_MaxSlZero_Rejects()
        {
            var result = CopyLinkRuleValidator.ValidateOptionalRules(null, null, 0m, null);

            Assert.That(result, Is.Not.Null);
        }

        [Test]
        public void ValidateOptionalRules_TrailingSlNegative_Rejects()
        {
            var result = CopyLinkRuleValidator.ValidateOptionalRules(null, null, null, -1m);

            Assert.That(result, Is.Not.Null);
        }
    }
}
