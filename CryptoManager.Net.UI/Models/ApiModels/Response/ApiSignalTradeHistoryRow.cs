using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    /// <summary>One row on the P&amp;L / Order History tabs - single-sided, no Master* fields and no
    /// reconciliation status dot (unlike ApiCopyReconciliationRow - there is no Master leg to compare
    /// against).</summary>
    public record ApiSignalTradeHistoryRow
    {
        public int SignalTradeId { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public SharedOrderSide Side { get; set; }
        public string Status { get; set; } = string.Empty;
        public decimal ChildQty { get; set; }
        public decimal? ChildEntryPrice { get; set; }
        public decimal? ChildExitPrice { get; set; }
        public decimal? Value { get; set; }
        public decimal? RealizedPnlAbs { get; set; }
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
