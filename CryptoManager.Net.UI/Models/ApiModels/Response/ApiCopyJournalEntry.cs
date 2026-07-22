namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public enum CopyJournalLevel
    {
        Info,
        Warning,
        Error
    }

    public enum CopyJournalEventType
    {
        GroupCreated,
        GroupUpdated,
        GroupDeleted,
        GroupPaused,
        GroupResumed,
        LinkCreated,
        LinkUpdated,
        LinkDeleted,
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
        // Note: this enum was already missing MasterEntryFilled/MasterExitFilled/MasterTpSet/MasterTpMoved/
        // MasterTpCancelled/MasterSlSet/MasterSlMoved/MasterSlCancelled/DailyLimitExceeded (added to the
        // server-side CryptoManager.Net.Database.Models.CopyJournalEventType before Prompt 2.4) - a
        // pre-existing gap, not introduced here. Only the values this change adds are kept in sync below.
        MasterEntryOrderPlaced,
        MasterEntryOrderMoved,
        MasterEntryOrderCancelled,
        EntryOrderSynced
    }

    public record ApiCopyJournalEntry
    {
        public int Id { get; set; }
        public int CopyGroupId { get; set; }
        public int? CopyTradeId { get; set; }
        public DateTime Timestamp { get; set; }
        public CopyJournalLevel Level { get; set; }
        public CopyJournalEventType EventType { get; set; }
        public string MessageJson { get; set; } = "{}";
    }
}
