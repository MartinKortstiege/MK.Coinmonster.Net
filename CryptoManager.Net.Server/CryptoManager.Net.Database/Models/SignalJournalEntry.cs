namespace CryptoManager.Net.Database.Models
{
    public class SignalJournalEntry
    {
        public int Id { get; set; }

        public int UserId { get; set; }
        public virtual User User { get; set; } = default!;

        public int? SignalSourceId { get; set; }
        public virtual SignalSource? SignalSource { get; set; }

        // No FK/navigation to a SignalGroup yet - that table doesn't exist until ST-3. Plain nullable int for
        // now; ST-3 adds the relation once SignalGroups exists (mirrors CopyJournalEntry.CopyGroupId's role).
        public int? SignalGroupId { get; set; }

        public DateTime Timestamp { get; set; }
        public SignalJournalLevel Level { get; set; }
        public SignalJournalEventType EventType { get; set; }
        public string MessageJson { get; set; } = "{}";
    }

    public enum SignalJournalLevel
    {
        /// <summary>Noisy, non-actionable events (e.g. a duplicate signal discarded by the idempotency gate) -
        /// deliberately below Info so a future journal viewer (ST-6) can filter these out by default.</summary>
        Debug,
        Info,
        Warning,
        Error
    }

    public enum SignalJournalEventType
    {
        /// <summary>A signal passed the idempotency gate and was published to the Signal channel.</summary>
        Received,
        /// <summary>SourceRef already existed in ProcessedSignalEvents - discarded, never published.</summary>
        Duplicate,
        /// <summary>Rejected for a structural reason before ever becoming a Signal (e.g. Manual endpoint
        /// validation failure) - not a duplicate, not a parse failure (those are source-specific event types
        /// added by later stories, e.g. Telegram's "Unparsed").</summary>
        Rejected
    }
}
