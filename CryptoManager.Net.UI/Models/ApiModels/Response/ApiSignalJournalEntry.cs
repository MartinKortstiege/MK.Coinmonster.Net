namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public enum SignalJournalLevel
    {
        Debug,
        Info,
        Warning,
        Error
    }

    public enum SignalJournalEventType
    {
        Received,
        Duplicate,
        Rejected,
        GroupCreated,
        GroupUpdated,
        GroupDeleted,
        GroupPaused,
        GroupResumed,
        LinkCreated,
        LinkUpdated,
        LinkDeleted,
        SymbolBlockAdded,
        SymbolBlockRemoved
    }

    public record ApiSignalJournalEntry
    {
        public int Id { get; set; }
        public int? SignalSourceId { get; set; }
        public int? SignalGroupId { get; set; }
        public DateTime Timestamp { get; set; }
        public SignalJournalLevel Level { get; set; }
        public SignalJournalEventType EventType { get; set; }
        public string MessageJson { get; set; } = "{}";
    }
}
