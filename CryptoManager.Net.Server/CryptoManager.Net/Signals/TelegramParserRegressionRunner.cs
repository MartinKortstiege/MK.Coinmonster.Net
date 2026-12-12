namespace CryptoManager.Net.Signals
{
    /// <summary>One saved regression test case (TG-3 AC #4): a raw message text plus the parse result it is
    /// expected to produce against the source's current templates. Pure in-memory shape - the web layer maps
    /// a saved TelegramParserTestCase row's ExpectedResultJson to/from this.</summary>
    public record TelegramParserTestCaseDefinition(string Text, TelegramParseResult Expected);

    public record TelegramParserTestCaseOutcome(string Text, TelegramParseResult Expected, TelegramParseResult Actual, bool Passed);

    /// <summary>Runs every saved test case against the current templates and compares actual vs. expected -
    /// the "Alle Testfälle prüfen" button's server-side logic (TG-3 AC #4). A pure class like
    /// TelegramSignalParser itself, so it's independently fixture-testable.</summary>
    public static class TelegramParserRegressionRunner
    {
        public static IReadOnlyList<TelegramParserTestCaseOutcome> Run(IReadOnlyList<TelegramTemplateDefinition> templates, TelegramNormalizationRules rules, IReadOnlyList<TelegramParserTestCaseDefinition> testCases)
        {
            var outcomes = new List<TelegramParserTestCaseOutcome>();
            foreach (var testCase in testCases)
            {
                var actual = TelegramSignalParser.TryParse(testCase.Text, templates, rules);
                outcomes.Add(new TelegramParserTestCaseOutcome(testCase.Text, testCase.Expected, actual, Matches(testCase.Expected, actual)));
            }
            return outcomes;
        }

        /// <summary>Confidence and TemplateName are deliberately excluded - a template rename or a tweak to
        /// the confidence formula shouldn't fail every saved test case; what matters for "did this still
        /// parse the way the author expects" is the resulting signal shape.</summary>
        private static bool Matches(TelegramParseResult expected, TelegramParseResult actual)
        {
            if (expected.Matched != actual.Matched)
                return false;
            if (!expected.Matched)
                return true;

            return expected.Action == actual.Action
                && string.Equals(expected.Symbol, actual.Symbol, StringComparison.OrdinalIgnoreCase)
                && expected.Side == actual.Side
                && expected.Entry == actual.Entry
                && expected.Tp == actual.Tp
                && expected.Sl == actual.Sl
                && QtyEquals(expected.Qty, actual.Qty)
                && string.Equals(expected.Ref, actual.Ref, StringComparison.Ordinal);
        }

        private static bool QtyEquals(QtySpec? expected, QtySpec? actual)
        {
            if (expected is null || actual is null)
                return expected is null && actual is null;
            return expected.Mode == actual.Mode && expected.Value == actual.Value;
        }
    }
}
