namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public enum SignalJournalLevel
    {
        Debug,
        Info,
        Warning,
        Error
    }

    // Kept byte-for-byte in sync with the server's own SignalJournalEntry.SignalJournalEventType (raw enum
    // names travel end-to-end via the global JsonStringEnumConverter, same house convention every other
    // duplicated client-side enum uses) - was missing every ST-4/ST-5 value until this pass; nothing in the
    // UI renders these yet (no Signal-Feed page - that's ST-6), but keeping it in sync now avoids a silent
    // deserialization gap once that page exists.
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
        SymbolBlockRemoved,
        PositionOpened,
        PositionMatched,
        CorrelationAmbiguous,
        CorrelationNoMatch,
        TradeOpened,
        TradePartiallyClosed,
        TradeClosed,
        TpSlModified,
        Error,
        EquityGuardTriggered,
        EquityGuardWarning,
        DailyLimitExceeded,
        ApprovalPending,
        ApprovalGranted,
        ApprovalRejected,
        ApprovalExpired,
        PanicTriggered,
        SignalReconciliationDiverged,
        SignalReconciliationRecovered,
        BookkeepingClosed,

        // TG-2/TG-3 Telegram ingest events - were missing here, which would have thrown a JsonException on
        // any real Telegram journal entry (JsonStringEnumConverter has no tolerant fallback) the moment a
        // Telegram source actually ran. See the server's own SignalJournalEventType for the authoritative doc
        // comments on each of these.
        Unparsed,
        StaleSignal,
        Edited,
        SourcePollDegraded,
        SourcePollRecovered,

        // TG-4 ambiguous-correlation approval events - see the server's own SignalJournalEventType for the
        // authoritative doc comments on each of these.
        CorrelationApprovalPending,
        CorrelationApprovalResolved,
        CorrelationApprovalRejected,
        CorrelationApprovalExpired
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
