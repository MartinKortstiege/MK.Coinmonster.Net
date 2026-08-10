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
        MasterEntryOrderPlaced,
        MasterEntryOrderMoved,
        MasterEntryOrderCancelled,
        EntryOrderSynced,
        // Was missing until the position-history detail popup needed to deserialize entries of exactly
        // these types - RestService's JsonStringEnumConverter throws on an unrecognized name rather than
        // defaulting, so any gap here isn't just cosmetic, it breaks deserializing the whole response.
        MasterEntryFilled,
        MasterExitFilled,
        MasterTpSet,
        MasterTpMoved,
        MasterTpCancelled,
        MasterSlSet,
        MasterSlMoved,
        MasterSlCancelled,
        DailyLimitExceeded,
        PartiallyClosed,
        ManualClose,
        ManualSync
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
