using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    public enum SignalTradeSlMode
    {
        Native,
        EngineManaged
    }

    public enum SignalTradeStatus
    {
        Pending,
        Copied,
        Rejected,
        Closed,
        Error,
        /// <summary>Queued (Pending, a mirrored entry order was open) but no fill ever came before the
        /// position it belongs to was otherwise closed/invalidated - matches CopyTradeStatus.Cancelled.</summary>
        Cancelled,
        /// <summary>ST-5: the link has ApprovalRequired=true, so SignalTradeExecutor deferred execution
        /// instead of placing an order - a matching SignalPendingApproval row exists. Transitions to
        /// Copied/Rejected/Error once answered (Approve re-enters the normal execution path; Reject/timeout
        /// mark it Rejected directly), same as any other terminal-status trade.</summary>
        PendingApproval
    }

    /// <summary>Signal-Trading's link-level trade bookkeeping - mirrors CopyTrade's shape minus everything
    /// Master-specific (Signal-Trading has no Master order to mirror a quantity from; see
    /// SignalLink.SizingMode instead). One row per (SignalLinkId, SignalPositionId) - the unique index below
    /// is the engine's own idempotency guard, mirroring CopyTrade's (CopyLinkId, MasterOrderId) index:
    /// SignalIngestGate/ProcessedSignalEvents is the publish-time dedup gate (see ST-4 plan), this index is
    /// only the passive last-line-of-defense against a crash-restart double-publish race - SignalEngineService
    /// itself runs no second dedup check, exactly like CopyEngineService.</summary>
    [Index(nameof(SignalLinkId), nameof(SignalPositionId), IsUnique = true)]
    public class SignalTrade
    {
        public int Id { get; set; }

        public int SignalLinkId { get; set; }
        public virtual SignalLink SignalLink { get; set; } = default!;

        public int SignalPositionId { get; set; }
        public virtual SignalPosition SignalPosition { get; set; } = default!;

        public string Symbol { get; set; } = string.Empty;
        public string BaseAsset { get; set; } = string.Empty;
        public string QuoteAsset { get; set; } = string.Empty;
        public SharedOrderSide Side { get; set; }

        [Precision(28, 8)]
        public decimal ChildQty { get; set; }
        [Precision(28, 8)]
        public decimal? ChildEntryPrice { get; set; }
        public string? ChildEntryOrderId { get; set; }
        public string? ChildTpOrderId { get; set; }
        public string? ChildSlOrderId { get; set; }

        /// <summary>The Child's own fill price on its most recent close (partial or final) - overwritten on
        /// every close event, same convention as CopyTrade.ChildExitPrice.</summary>
        [Precision(28, 8)]
        public decimal? ChildExitPrice { get; set; }
        public string? ChildExitOrderId { get; set; }

        [Precision(28, 8)]
        public decimal? TpPrice { get; set; }
        [Precision(28, 8)]
        public decimal? SlPrice { get; set; }

        public SignalTradeSlMode SlMode { get; set; }
        public SignalTradeStatus Status { get; set; }

        /// <summary>The signal's own EntryPrice at Open time, when the source supplied one - kept separate
        /// from ChildEntryPrice (the Child's real fill price) so SlippagePct can compare the two afterwards.
        /// Null when the Open signal carried no EntryPrice.</summary>
        [Precision(28, 8)]
        public decimal? SignalPriceEntry { get; set; }

        /// <summary>(ChildEntryPrice - SignalPriceEntry) / SignalPriceEntry * 100 - same plain, unsigned
        /// formula CopyTrade's own slippage calc in CopyTradeExecutor.PlaceEntryOrderAsync uses (not
        /// side-corrected there either). Null whenever SignalPriceEntry is null.</summary>
        [Precision(9, 4)]
        public decimal? SlippagePct { get; set; }

        /// <summary>Incremented each time a mirrored open order for this trade is cancel+replaced - fed into
        /// CopyOrderIds.Build's revision parameter, same role as CopyTrade.EntryAmendCount.</summary>
        public int EntryAmendCount { get; set; }
        /// <summary>Incremented each time a new Child-side close order is placed for this trade - same role as
        /// CopyTrade.ExitAttemptCount.</summary>
        public int ExitAttemptCount { get; set; }

        /// <summary>SignalRejectReasonCode.ToString(), or an exchange error code - same free-form convention
        /// as CopyTrade.RejectReasonCode.</summary>
        public string? RejectReasonCode { get; set; }
        public string? RejectDetailJson { get; set; }

        [Precision(28, 8)]
        public decimal? RealizedPnl { get; set; }
        public DateTime? LastRealizedAt { get; set; }

        public DateTime CreatedAt { get; set; }
        public DateTime? ClosedAt { get; set; }

        public virtual List<SignalJournalEntry> JournalEntries { get; set; } = new List<SignalJournalEntry>();
    }
}
