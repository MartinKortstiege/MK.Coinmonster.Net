namespace CryptoManager.Net.Database.Models
{
    public class CopyJournalEntry
    {
        public int Id { get; set; }

        public int UserId { get; set; }
        public virtual User User { get; set; } = default!;

        public int CopyGroupId { get; set; }
        public virtual CopyGroup CopyGroup { get; set; } = default!;

        public int? CopyTradeId { get; set; }
        public virtual CopyTrade? CopyTrade { get; set; }

        public DateTime Timestamp { get; set; }
        public CopyJournalLevel Level { get; set; }
        public CopyJournalEventType EventType { get; set; }
        public string MessageJson { get; set; } = "{}";
    }

    public enum CopyJournalLevel
    {
        Info,
        Warning,
        Error
    }

    public enum CopyJournalEventType
    {
        // Configuration events (US-2)
        GroupCreated,
        GroupUpdated,
        GroupDeleted,
        GroupPaused,
        GroupResumed,
        LinkCreated,
        LinkUpdated,
        LinkDeleted,

        // Engine events (US-3+, unused until then)
        MasterFill,
        Copied,
        Rejected,
        TpSlSynced,
        SlCapped,
        TrailingMoved,
        Closed,
        Error,
        ForceCopy,
        ApprovalSent,
        ApprovalAnswer,

        // Granular master-tracker events (US-3); MasterFill above is now unused going forward but
        // kept in place to avoid renumbering existing values (this enum is stored as int in SQL).
        MasterEntryFilled,
        MasterExitFilled,
        MasterTpSet,
        MasterTpMoved,
        MasterTpCancelled,
        MasterSlSet,
        MasterSlMoved,
        MasterSlCancelled,

        // CopyEngine events (US-4)
        DailyLimitExceeded
    }
}
