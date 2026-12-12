using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Models.Response
{
    /// <summary>Status dot for a reconciliation row (P&amp;L / Order History tabs) - see
    /// CopyReconciliationCalculator.ComputeStatus for the exact rule.</summary>
    public enum CopyReconciliationStatus
    {
        /// <summary>Child's realized profit is at or above Master's profit × Factor, within the -10%
        /// tolerance band (always green when Child did strictly better).</summary>
        Green,
        /// <summary>Both sides closed, but Child's realized profit is more than 10% under the expected
        /// target - or the Child's mirror explicitly failed (Rejected/Error/Cancelled) despite Master
        /// closing successfully.</summary>
        Red,
        /// <summary>No matching trade found on the other side at all (Master with no Child mirror, or a
        /// Child trade with no corresponding Master order).</summary>
        Yellow,
        /// <summary>Order History tab only - one or both sides are still open, nothing to reconcile yet.</summary>
        Pending
    }

    /// <summary>One reconciliation row - a Master MasterTrade and/or its mirrored Child CopyTrade(s), joined
    /// by MasterTrade.ExchangeOrderId == CopyTrade.MasterOrderId. Either side can be entirely absent (a
    /// missing match, see CopyReconciliationStatus.Yellow) - HasMasterTrade/HasChildTrade disambiguate a
    /// real zero from "no row on this side".</summary>
    public record ApiCopyReconciliationRow
    {
        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }

        public bool HasMasterTrade { get; set; }
        public string? MasterStatus { get; set; }
        public decimal? MasterQty { get; set; }
        /// <summary>Notional at close - MasterQty × MasterTrade.ExitPrice. Null while still open (Order
        /// History tab only).</summary>
        public decimal? MasterValue { get; set; }
        public decimal? MasterProfitAbs { get; set; }
        /// <summary>Return-on-notional (MasterProfitAbs / (EntryPrice × Qty) × 100), same convention as
        /// ApiCopyGroupPerformance's own Pct fields. Null when notional is zero.</summary>
        public decimal? MasterProfitPct { get; set; }
        public decimal? MasterFeesUsdt { get; set; }
        /// <summary>True when MasterFeesUsdt's exit portion used the time-window approximation fallback
        /// (the exit was detected via position-diff, not a real order-fill, so there's no real order id to
        /// look the exit fee up by) - see MasterTrade.ExitOrderId's own doc comment.</summary>
        public bool MasterFeesApproximate { get; set; }
        public DateTime? MasterClosedAt { get; set; }
        public DateTime MasterCreatedAt { get; set; }

        public bool HasChildTrade { get; set; }
        public string? ChildStatus { get; set; }
        public decimal? ChildQty { get; set; }
        /// <summary>Notional at close - ChildQty × CopyTrade.ChildExitPrice. Null while still open, or for
        /// history predating the ChildExitPrice field (existing rows show null, not a wrong value).</summary>
        public decimal? ChildValue { get; set; }
        public decimal? ChildProfitAbs { get; set; }
        public decimal? ChildProfitPct { get; set; }
        public decimal? ChildFeesUsdt { get; set; }
        public DateTime? ChildClosedAt { get; set; }
        public DateTime ChildCreatedAt { get; set; }

        /// <summary>True when the Child side was closed independently on the exchange (CopyTrade.
        /// ClosedIndependentlyOfMaster - e.g. a native TP/SL/Trailing-stop, or a manual close) rather than via
        /// a normal Master-mirrored exit - no real ChildValue/ChildProfitAbs is known in that case, since the
        /// app never observed the close itself. Takes visual precedence over Status in the UI.</summary>
        public bool ChildClosedIndependently { get; set; }

        public CopyReconciliationStatus Status { get; set; }
    }

    public record ApiCopyReconciliationPage
    {
        public IEnumerable<ApiCopyReconciliationRow> Items { get; set; } = [];
        public bool HasMore { get; set; }
    }
}
