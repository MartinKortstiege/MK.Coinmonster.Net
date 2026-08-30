using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    [Index(nameof(CopyLinkId), nameof(MasterOrderId), IsUnique = true)]
    public class CopyTrade
    {
        public int Id { get; set; }

        public int CopyLinkId { get; set; }
        public virtual CopyLink CopyLink { get; set; } = default!;

        public string MasterOrderId { get; set; } = string.Empty;
        public string MasterTradeIds { get; set; } = "[]";

        /// <summary>
        /// Real FK to the MasterTrade row for this CopyTrade's underlying (CopyGroupId, Symbol, PositionSide)
        /// open position - set at creation time by every path that can create a CopyTrade row (event-driven
        /// entry, pending Limit entry, manual Sync, PositionReconciliationService's bootstrap), NOT derived
        /// from MasterOrderId. MasterOrderId stays exactly as-is (its own idempotency/uniqueness contract is
        /// unchanged) - it's frequently a synthetic marker (BOOTSTRAP-..., CPY-... manual-sync id,
        /// reconcile-autorecovery|...) with no relation to the real Master order, which is exactly why
        /// CopyController.MergeAndSort's reconciliation join couldn't reliably match Master/Child rows into
        /// one line before this field existed - confirmed live (CoinTech02, 2026-08-04): a real Master fill
        /// and its real Child fill routinely ended up disconnected because whichever of those four paths
        /// happened to place the real order never referenced the real Master order id. Null on rows created
        /// before this field existed - MergeAndSort falls back to the old string match for those.
        /// </summary>
        public int? MasterTradeId { get; set; }
        public virtual MasterTrade? MasterTrade { get; set; }

        public string Symbol { get; set; } = string.Empty;
        /// <summary>
        /// Populated from MasterEvent.BaseAsset/QuoteAsset at CopyTrade creation time - kept alongside the
        /// combined Symbol so callers that only have the CopyTrade row (e.g.
        /// PositionReconciliationService's open-order safety net, Prompt 2.4) can still build a SharedSymbol
        /// without having to split Symbol themselves (not reliably possible in general — quote assets vary
        /// by exchange/pair, e.g. USDT/USDC/USD/BTC/ETH).
        /// </summary>
        public string BaseAsset { get; set; } = string.Empty;
        public string QuoteAsset { get; set; } = string.Empty;
        public SharedOrderSide Side { get; set; }

        [Precision(28, 8)]
        public decimal MasterQty { get; set; }
        [Precision(28, 8)]
        public decimal MasterEntryPrice { get; set; }

        [Precision(28, 8)]
        public decimal ChildQty { get; set; }
        [Precision(28, 8)]
        public decimal? ChildEntryPrice { get; set; }
        public string? ChildEntryOrderId { get; set; }
        public string? ChildTpOrderId { get; set; }
        public string? ChildSlOrderId { get; set; }

        /// <summary>
        /// The Child's own fill price on its most recent close (partial or final) - overwritten on every
        /// close event, same "always reflects the latest close" convention MasterTrade.ExitPrice already
        /// uses. Null for a trade that's never had any exit yet. Needed (alongside ChildExitOrderId) for the
        /// Copytrading reconciliation tabs' "Child Value"/fee-lookup - previously nothing on the Child side
        /// persisted an exit price at all, only ChildEntryPrice.
        /// </summary>
        [Precision(28, 8)]
        public decimal? ChildExitPrice { get; set; }

        /// <summary>The Child's own close order id from its most recent close - always a real exchange order
        /// id (PlaceMarketOrderAsync never returns a synthetic one, unlike some Master-side exit detection
        /// paths - see MasterTrade.ExitOrderId's own doc comment). Used to look up this close's real fee.</summary>
        public string? ChildExitOrderId { get; set; }

        [Precision(28, 8)]
        public decimal? TpPrice { get; set; }
        [Precision(28, 8)]
        public decimal? SlPrice { get; set; }
        [Precision(28, 8)]
        public decimal? TrailingHighWatermark { get; set; }

        public CopyTradeSlMode SlMode { get; set; }
        public CopyTradeStatus Status { get; set; }

        /// <summary>
        /// Incremented each time an open mirrored entry Limit order is cancel+replaced (Master amended
        /// price/qty, or the race-condition escalation in CopyTradeExecutor.HandleEntryFilledAsync cancels a
        /// still-open Limit and places a Market order instead). Durably persisted before each replace attempt
        /// so a crash mid-replace resumes deterministically - fed into CopyOrderIds.Build's revision
        /// parameter to avoid reusing a ClientOrderId a just-cancelled order already used (Bybit remembers
        /// ClientOrderIds even after cancel/fill and rejects a repeat).
        /// </summary>
        public int EntryAmendCount { get; set; }

        /// <summary>
        /// Incremented each time a new Child-side close order is placed for this trade (CopyTradeExecutor.
        /// HandleExitFilledAsync). A single trade can be closed across multiple exit events when the Master
        /// only partially closes its position at a time (Status stays Copied with reduced MasterQty/ChildQty
        /// until the final exit fully closes it) - reusing the same ClientOrderId for a second, later partial
        /// close would collide with the first (Bybit remembers ClientOrderIds even after fill/cancel and
        /// rejects a repeat, the same reason EntryAmendCount exists). Fed into CopyOrderIds.Build's revision
        /// parameter, same mechanism as EntryAmendCount.
        /// </summary>
        public int ExitAttemptCount { get; set; }

        public string? RejectReasonCode { get; set; }
        public string? RejectDetailJson { get; set; }

        /// <summary>
        /// Realized PnL for this trade's total lifetime-to-date closes (updated on every partial close, final
        /// value once Status = Closed) - (exitPrice - ChildEntryPrice) * closedQty, sign-corrected for Side
        /// (a Short profits when price falls). Null until the first exit fill; computed in
        /// CopyTradeExecutor.HandleExitFilledAsync alongside the same value already logged to the journal.
        /// </summary>
        [Precision(28, 8)]
        public decimal? RealizedPnl { get; set; }

        /// <summary>
        /// When RealizedPnl was last updated (every close, partial or final) - separate from ClosedAt, which
        /// only ever gets set on the FINAL close and stays null for a still-open trade with an earlier
        /// partial realization. Needed so "performance today" can find today's partial-close contributions
        /// on trades that are still open.
        /// </summary>
        public DateTime? LastRealizedAt { get; set; }

        public DateTime CreatedAt { get; set; }
        public DateTime? ClosedAt { get; set; }

        /// <summary>True when this trade was closed as "Child was already flat" (Reason "AlreadyFlatOnChild"
        /// in the journal) instead of via a normal Master-mirrored exit - the Child position was closed
        /// independently (e.g. an exchange-native TP/SL/Trailing-stop, or a manual close directly on the
        /// exchange) while the Master (from the app's perspective) still held or was itself just closing the
        /// position. No real exit price/RealizedPnl is known, since the app never observed the close itself.</summary>
        public bool ClosedIndependentlyOfMaster { get; set; }

        public virtual List<CopyJournalEntry> JournalEntries { get; set; } = new List<CopyJournalEntry>();
    }

    public enum CopyTradeSlMode
    {
        Native,
        EngineManaged
    }

    public enum CopyTradeStatus
    {
        Pending,
        Copied,
        Rejected,
        AwaitingApproval,
        Closed,
        Error,
        /// <summary>Queued (Pending, a mirrored entry Limit order was open) but the Master's order was cancelled before it ever filled - nothing was really opened.</summary>
        Cancelled
    }
}
