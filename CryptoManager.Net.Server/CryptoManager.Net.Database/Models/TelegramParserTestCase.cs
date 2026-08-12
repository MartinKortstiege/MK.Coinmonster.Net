namespace CryptoManager.Net.Database.Models
{
    /// <summary>TG-3: one saved regression test case for a Telegram source's templates (AC #4's "speicherbare
    /// Regressionsliste") - a raw message text plus the parse result it's expected to produce, checked on
    /// demand by TelegramParserRegressionRunner against the source's current templates. ExpectedResultJson
    /// serializes a Signals.TelegramParseResult, the same "structured data as a JSON column" convention as
    /// SignalSource.ConfigJson/SignalJournalEntry.MessageJson.</summary>
    public class TelegramParserTestCase
    {
        public int Id { get; set; }

        public int SignalSourceId { get; set; }
        public virtual SignalSource SignalSource { get; set; } = default!;

        public string Text { get; set; } = string.Empty;
        public string ExpectedResultJson { get; set; } = "{}";
        public DateTime CreatedAt { get; set; }
    }
}
