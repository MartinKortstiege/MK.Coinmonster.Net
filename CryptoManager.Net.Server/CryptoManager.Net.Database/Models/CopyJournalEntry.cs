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
        DailyLimitExceeded,

        // Entry-order mirroring events (Prompt 2.4)
        MasterEntryOrderPlaced,
        MasterEntryOrderMoved,
        MasterEntryOrderCancelled,
        /// <summary>Child-side entry-order placed/moved/cancelled, mirroring TpSlSynced's convention of one type covering all three sub-actions, differentiated via the logged payload.</summary>
        EntryOrderSynced,

        /// <summary>Master closed only part of its position - the matching proportion was closed on the Child too, but the CopyTrade stays open (Status still Copied) with reduced MasterQty/ChildQty.</summary>
        PartiallyClosed,

        /// <summary>User-triggered Close button on the positions dashboard (CopyController.ClosePositionAsync) - independent of the automated event pipeline, so not tied to a CopyTradeId.</summary>
        ManualClose,
        /// <summary>User-triggered Copy/sync button on the positions dashboard (CopyController.SyncPositionAsync) - places the delta order needed to bring the Child back to Master*Factor and clears CopyLink.RequiresManualSync on success.</summary>
        ManualSync,

        /// <summary>PositionReconciliationService flipped CopyLink.RequiresManualSync - true means a divergence was detected (Warning level), false means a subsequent sweep found it back in sync (Info level). Not tied to a CopyTradeId since it's link-wide, not trade-specific.</summary>
        RequiresManualSyncChanged,

        /// <summary>EquityGuardService force-closed every open Child position for a link and set CopyLink.CopyingStopped = true (Error level - always needs the user's attention, never auto-resumes). Not tied to a CopyTradeId since it can affect several trades at once.</summary>
        EquityGuardTriggered,
        /// <summary>EquityGuardService's loss ratio is approaching (within 10%/5% of) a link's configured threshold but hasn't breached it yet (Warning level) - see CopyLink.EquityGuardLastWarnedTier.</summary>
        EquityGuardWarning,

        /// <summary>User-triggered "stop copying this coin" on the positions dashboard (CopyController.StopCopyingPositionAsync) - a CopyLinkSymbolBlock row was added (or downgraded from Paused) for this (link, symbol, side) with Mode = SoftStop. Not tied to a CopyTradeId since it applies to future entries, not any specific trade.</summary>
        SymbolCopyingStopped,
        /// <summary>User-triggered "resume copying this coin" (CopyController.ResumeCopyingPositionAsync) - the matching CopyLinkSymbolBlock row was removed.</summary>
        SymbolCopyingResumed,
        /// <summary>User-triggered "pause copying this coin" on the positions dashboard (CopyController.PauseCopyingPositionAsync) - a CopyLinkSymbolBlock row was added (or upgraded from SoftStop) for this (link, symbol, side) with Mode = Paused, so nothing at all is mirrored anymore.</summary>
        SymbolCopyingPaused,
        /// <summary>A Master exit (Close/PartialClose) was NOT mirrored because the (link, symbol, side) block is in Paused mode - SoftStop still mirrors exits, only Paused skips them.</summary>
        ExitSkippedSymbolPaused,
        /// <summary>A Master TP/SL change was NOT mirrored because a CopyLinkSymbolBlock row exists for this (link, symbol, side), in either SoftStop or Paused mode.</summary>
        TpSlSkippedSymbolStopped,

        /// <summary>SimulatorMasterEventSource refused to start a replay (Error level) - always the hard live-trading safety guard (an enabled Child resolves to a Live environment). Never bypassable.</summary>
        SimulatorReplayRefused,
        /// <summary>SimulatorMasterEventSource reached the end of its loaded SimulatorPlan and set the group to Paused (Info level) - the only signal that a replay finished rather than silently stopped.</summary>
        SimulatorReplayCompleted,

        /// <summary>CopyTradeExecutor.TryApplyMaxLeverageAsync's SetLeverageAsync call failed (Warning level) - most commonly the exchange rejecting a leverage change while a position is already open on that symbol (even the opposite side, e.g. Bybit sharing leverage per-symbol rather than per-side). The trade still proceeds at whatever leverage was already active on the exchange instead of the desired/configured one - previously silent (server log only), now visible in the journal.</summary>
        LeverageSetFailed,

        /// <summary>PositionReconciliationService's orphan safety net (Warning level) - the Master no longer holds a position for a (link, symbol, side) the Child still has a real, tracked position open for (most commonly a lost/missed ExitFilled event), confirmed for 3 consecutive sweeps in a row. Logged once per detection cycle, whether or not it was also auto-closed (see OrphanedPositionAutoClosed) - a negative/zero UnrealizedPnl at detection time means it's left open and re-checked every sweep, not force-closed at a loss.</summary>
        OrphanedPositionDetected,
        /// <summary>PositionReconciliationService auto-closed a confirmed orphaned position (Warning level, see OrphanedPositionDetected) because it was profitable (UnrealizedPnl > 0) at the moment the 3-sweep confirmation completed or on a later sweep once it turned profitable - via a synthetic ExitFilled event through the normal CopyTradeExecutor.HandleExitFilledAsync pipeline (so Soft-Stop/Paused are still respected). Never fires for a position at a loss - see OrphanedPositionDetected.</summary>
        OrphanedPositionAutoClosed,

        /// <summary>User-triggered manual Take-Profit/Stop-Loss set on the positions dashboard
        /// (CopyController.SetPositionTpSlAsync) - an absolute Child-only price the user chose themselves,
        /// bypassing the normal Master-mirrored ratio translation. Always paired with a SoftStop block for
        /// the same (link, symbol, side) so the TP/SL reconciliation sweep doesn't revert it - see
        /// SymbolCopyingStopped, logged alongside this on the same request.</summary>
        ManualTpSlSet,

        /// <summary>User set (or changed) their own CopySymbolMapping for a Master coin whose name doesn't
        /// exist as-is on this Child exchange (CopyController.SetSymbolMappingAsync) - Info level, not a
        /// warning, since this is a deliberate, one-time setup action, not an error condition.</summary>
        SymbolMappingSet
    }
}
