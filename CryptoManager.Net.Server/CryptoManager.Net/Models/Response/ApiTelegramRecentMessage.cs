namespace CryptoManager.Net.Models.Response
{
    /// <summary>One of the last 50 messages received by a Telegram source (TG-3 AC #4's test-case source
    /// material) - read from the existing SignalJournalEntry Unparsed/Received rows rather than a new
    /// message-log table (the journal already carries the raw text for both event types).</summary>
    public record ApiTelegramRecentMessage
    {
        public DateTime Timestamp { get; set; }
        public string EventType { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
    }
}
