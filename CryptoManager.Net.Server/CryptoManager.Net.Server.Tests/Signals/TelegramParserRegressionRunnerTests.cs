using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Signals;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Signals
{
    public class TelegramParserRegressionRunnerTests
    {
        private static readonly IReadOnlyList<TelegramTemplateDefinition> Templates =
        [
            new TelegramTemplateDefinition("Open", "{side} {symbol} Entry {entry}", SignalAction.Open, true, 1),
            new TelegramTemplateDefinition("Close", "Close {symbol}", SignalAction.Close, true, 2)
        ];

        [Test]
        public void Run_MatchingExpectation_Passes()
        {
            var testCases = new List<TelegramParserTestCaseDefinition>
            {
                new("LONG BTCUSDT Entry 42000", new TelegramParseResult(true, "Open", SignalAction.Open, "BTCUSDT", SharedPositionSide.Long, 42000m, null, null, null, null, 1.0m))
            };

            var outcomes = TelegramParserRegressionRunner.Run(Templates, TelegramNormalizationRules.None, testCases);

            Assert.That(outcomes, Has.Count.EqualTo(1));
            Assert.That(outcomes[0].Passed, Is.True);
        }

        [Test]
        public void Run_MismatchedField_Fails()
        {
            var testCases = new List<TelegramParserTestCaseDefinition>
            {
                new("LONG BTCUSDT Entry 42000", new TelegramParseResult(true, "Open", SignalAction.Open, "ETHUSDT", SharedPositionSide.Long, 42000m, null, null, null, null, 1.0m))
            };

            var outcomes = TelegramParserRegressionRunner.Run(Templates, TelegramNormalizationRules.None, testCases);

            Assert.That(outcomes[0].Passed, Is.False);
            Assert.That(outcomes[0].Actual.Symbol, Is.EqualTo("BTCUSDT"));
        }

        [Test]
        public void Run_ExpectedNoMatchButActualMatches_Fails()
        {
            var testCases = new List<TelegramParserTestCaseDefinition>
            {
                new("LONG BTCUSDT Entry 42000", TelegramParseResult.NoMatch)
            };

            var outcomes = TelegramParserRegressionRunner.Run(Templates, TelegramNormalizationRules.None, testCases);

            Assert.That(outcomes[0].Passed, Is.False);
        }

        [Test]
        public void Run_ExpectedNoMatchAndActualNoMatch_Passes()
        {
            var testCases = new List<TelegramParserTestCaseDefinition>
            {
                new("just chatting, nothing to parse here", TelegramParseResult.NoMatch)
            };

            var outcomes = TelegramParserRegressionRunner.Run(Templates, TelegramNormalizationRules.None, testCases);

            Assert.That(outcomes[0].Passed, Is.True);
        }

        [Test]
        public void Run_DifferingConfidenceOrTemplateName_StillPasses()
        {
            // Confidence/TemplateName are deliberately excluded from the comparison - see
            // TelegramParserRegressionRunner.Matches' comment.
            var testCases = new List<TelegramParserTestCaseDefinition>
            {
                new("LONG BTCUSDT Entry 42000", new TelegramParseResult(true, "SomeOtherName", SignalAction.Open, "BTCUSDT", SharedPositionSide.Long, 42000m, null, null, null, null, 0.42m))
            };

            var outcomes = TelegramParserRegressionRunner.Run(Templates, TelegramNormalizationRules.None, testCases);

            Assert.That(outcomes[0].Passed, Is.True);
        }

        [Test]
        public void Run_MultipleTestCases_ReturnsOneOutcomePerCaseInOrder()
        {
            var testCases = new List<TelegramParserTestCaseDefinition>
            {
                new("Close BTCUSDT", new TelegramParseResult(true, "Close", SignalAction.Close, "BTCUSDT", null, null, null, null, null, null, 1.0m)),
                new("nonsense", TelegramParseResult.NoMatch)
            };

            var outcomes = TelegramParserRegressionRunner.Run(Templates, TelegramNormalizationRules.None, testCases);

            Assert.That(outcomes, Has.Count.EqualTo(2));
            Assert.That(outcomes[0].Text, Is.EqualTo("Close BTCUSDT"));
            Assert.That(outcomes[0].Passed, Is.True);
            Assert.That(outcomes[1].Text, Is.EqualTo("nonsense"));
            Assert.That(outcomes[1].Passed, Is.True);
        }
    }
}
