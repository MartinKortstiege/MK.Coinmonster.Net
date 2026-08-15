namespace CryptoManager.Net.Database.Models
{
    public class SignalJournalEntry
    {
        public int Id { get; set; }

        public int UserId { get; set; }
        public virtual User User { get; set; } = default!;

        public int? SignalSourceId { get; set; }
        public virtual SignalSource? SignalSource { get; set; }

        public int? SignalGroupId { get; set; }
        public virtual SignalGroup? SignalGroup { get; set; }

        public int? SignalTradeId { get; set; }
        public virtual SignalTrade? SignalTrade { get; set; }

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
        Rejected,

        // ST-3 group/link configuration events - mirror CopyJournalEventType's GroupCreated/GroupUpdated/.../
        // LinkCreated/LinkUpdated/... naming exactly.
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

        // ST-4 execution-engine events - mirror CopyJournalEventType's Copied/Rejected/PartiallyClosed/Closed
        // naming exactly.
        /// <summary>An Open signal correlated to no existing SignalPosition, so a new one was created.</summary>
        PositionOpened,
        /// <summary>SignalCorrelator matched a Close/PartialClose/ModifyTpSl signal to exactly one open
        /// SignalPosition (either via RefSourceRef or the youngest-open-position fallback).</summary>
        PositionMatched,
        /// <summary>SignalCorrelator found 2+ open SignalPositions matching a signal's fallback criteria -
        /// never auto-resolved, logged as a Warning with the candidate list.</summary>
        CorrelationAmbiguous,
        /// <summary>SignalCorrelator found no open SignalPosition matching a Close/PartialClose/ModifyTpSl
        /// signal (neither its RefSourceRef nor the fallback criteria) - the signal is dropped.</summary>
        CorrelationNoMatch,
        /// <summary>A SignalTradeExecutor step placed a real Child-side order for a signal on one link.</summary>
        TradeOpened,
        /// <summary>Signal-side counterpart to CopyJournalEventType.PartiallyClosed.</summary>
        TradePartiallyClosed,
        TradeClosed,
        TpSlModified,
        Error,

        // ST-5 protection events - mirror CopyJournalEventType's EquityGuardTriggered/EquityGuardWarning/
        // DailyLimitExceeded naming exactly.
        /// <summary>SignalGuardService force-closed every open Child position for a link and set
        /// SignalLink.OpeningStopped = true (Error level - always needs the user's attention, never
        /// auto-resumes). Not tied to a SignalTradeId since it can affect several trades at once.</summary>
        EquityGuardTriggered,
        /// <summary>SignalGuardService's loss ratio is approaching (within 10%/5% of) a link's configured
        /// threshold but hasn't breached it yet (Warning level).</summary>
        EquityGuardWarning,
        /// <summary>A link's rolling 24h DailyOpenLimit was exceeded - the triggering Open was rejected and
        /// SignalLink.OpeningStopped was set. Not tied to a SignalTradeId (link-wide going forward).</summary>
        DailyLimitExceeded,
        /// <summary>An Open signal on an ApprovalRequired link was deferred - a SignalPendingApproval row was
        /// created (Warning level, so SignalJournalTelegramDecorator mirrors it - see ST-5 acceptance
        /// criteria "kein eigener Bot-Flow in dieser Story").</summary>
        ApprovalPending,
        /// <summary>A human approved a pending Open - SignalTradeExecutor.ApproveAsync re-entered the normal
        /// execution path.</summary>
        ApprovalGranted,
        /// <summary>A human rejected a pending Open - the SignalTrade was marked Rejected.</summary>
        ApprovalRejected,
        /// <summary>SignalApprovalTimeoutService expired a still-Pending approval past its ExpiresAt - the
        /// SignalTrade was marked Rejected (RejectReasonCode=ApprovalExpired).</summary>
        ApprovalExpired,
        /// <summary>Group-wide kill-switch (SignalController.PanicAsync) - every open SignalTrade in the
        /// group was closed via the executor, the group and every link were paused. Not tied to a
        /// SignalTradeId (group-wide).</summary>
        PanicTriggered,

        // ST-6 reconciliation events - mirror CopyJournalEventType.RequiresManualSyncChanged, plus a
        // Signal-Trading-specific bookkeeping-close event (Copytrading's equivalent doesn't journal its
        // "both sides flat" cleanup at all - SignalReconciliationService does, for feed visibility).
        /// <summary>SignalReconciliationService found the Child's live TP/SL (or the Child position itself)
        /// diverged from what the SignalTrade row expects and set SignalLink.RequiresManualSync = true.
        /// Never auto-corrected - see SignalReconciliationService's own doc comment.</summary>
        SignalReconciliationDiverged,
        /// <summary>SignalReconciliationService found a previously-diverged link back in sync on a later
        /// sweep and cleared SignalLink.RequiresManualSync.</summary>
        SignalReconciliationRecovered,
        /// <summary>SignalReconciliationService found the Child position for an open SignalTrade already
        /// gone (closed via the dashboard, manually on the exchange, or a missed close signal) and marked
        /// the row Closed as pure bookkeeping - no order was placed.</summary>
        BookkeepingClosed,

        // TG-2 Telegram ingest events - no real Signal/Action exists yet (T3's free-text parser doesn't
        // exist), so every non-stale, non-edit message lands as Unparsed rather than becoming an executable
        // signal. See TelegramSignalSource's own doc comment.
        /// <summary>A Telegram message/channel_post was received, deduped, and passed the freshness check,
        /// but there is no parser yet (T3) to turn it into an executable Signal - journaled with its raw
        /// text for visibility/future manual takeover, no SignalTrade/SignalPosition involved.</summary>
        Unparsed,
        /// <summary>A Telegram message arrived older than the source's configured freshness window - never
        /// journaled as Unparsed, never executed (a late-arriving old signal is more dangerous than a
        /// dropped one).</summary>
        StaleSignal,
        /// <summary>A Telegram message was edited after receipt (edited_message/edited_channel_post) - purely
        /// informational, never triggers an automatic Modify. Shares the original message's SourceRef
        /// ({ChatId}:{MessageId}), so the Signal-Feed shows it right next to the original Unparsed entry.</summary>
        Edited,
        /// <summary>A Telegram source's shared poll loop hit its 3rd consecutive non-auth failure - Status
        /// set to Degraded. Recovers to SourcePollRecovered on the next successful poll.</summary>
        SourcePollDegraded,
        SourcePollRecovered,

        // TG-4 ambiguous-correlation approval events - mirror ApprovalPending/ApprovalGranted/
        // ApprovalRejected/ApprovalExpired's naming exactly (see SignalCorrelationPendingApproval).
        /// <summary>An ambiguous Close/PartialClose/ModifyTpSl correlation (2+ candidate SignalPositions, no
        /// RefSourceRef) was deferred as a SignalCorrelationPendingApproval instead of just journaled, because
        /// the group has at least one enabled SignalLink with ApprovalRequired=true.</summary>
        CorrelationApprovalPending,
        /// <summary>A human picked a candidate SignalPosition for a pending ambiguous correlation - the signal
        /// was dispatched to every enabled link against that position.</summary>
        CorrelationApprovalResolved,
        /// <summary>A human dismissed a pending ambiguous correlation outright - never executed.</summary>
        CorrelationApprovalRejected,
        /// <summary>SignalApprovalTimeoutService expired a still-Pending ambiguous-correlation approval past
        /// its ExpiresAt - never executed.</summary>
        CorrelationApprovalExpired,

        /// <summary>SignalTradeExecutor.TryApplyLeverageAsync's SetLeverageAsync call failed - the entry order
        /// still proceeds at whatever leverage the Child already had (mirrors CopyJournalEventType's own
        /// LeverageSetFailed - a silent failure here was exactly the real Copytrading incident this event type
        /// was added to prevent).</summary>
        LeverageSetFailed
    }
}
