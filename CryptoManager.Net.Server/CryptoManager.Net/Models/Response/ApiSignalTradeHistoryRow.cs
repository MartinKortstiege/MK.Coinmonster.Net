using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Models.Response
{
    /// <summary>One row on the P&amp;L / Order History tabs - a single SignalTrade, single-sided (no
    /// Master* fields, no reconciliation status dot - there is no Master leg to compare against, unlike
    /// ApiCopyReconciliationRow). Bookkeeping rows (Status == Closed &amp;&amp; ChildQty == 0 &amp;&amp;
    /// RealizedPnl == null - SignalReconciliationService's own "Child position gone" cleanup) are filtered
    /// out server-side before this is built, same convention as CopyController's own history endpoints.</summary>
    public record ApiSignalTradeHistoryRow
    {
        public int SignalTradeId { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public SharedOrderSide Side { get; set; }
        public string Status { get; set; } = string.Empty;
        public decimal ChildQty { get; set; }
        public decimal? ChildEntryPrice { get; set; }
        public decimal? ChildExitPrice { get; set; }
        /// <summary>Notional at close - ChildQty x ChildExitPrice. Null while still open.</summary>
        public decimal? Value { get; set; }
        public decimal? RealizedPnlAbs { get; set; }
        /// <summary>Return-on-notional (RealizedPnlAbs / (ChildEntryPrice x ChildQty) x 100), same convention
        /// as ApiCopyReconciliationRow's own Pct fields. Null when notional is zero.</summary>
        public decimal? RealizedPnlPct { get; set; }
        public decimal? FeesUsdt { get; set; }
        public decimal? SlippagePct { get; set; }
        public string? RejectReasonCode { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? ClosedAt { get; set; }
    }

    public record ApiSignalTradeHistoryPage
    {
        public IEnumerable<ApiSignalTradeHistoryRow> Items { get; set; } = [];
        public bool HasMore { get; set; }
    }
}
