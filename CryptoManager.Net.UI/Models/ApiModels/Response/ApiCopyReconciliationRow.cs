using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public enum CopyReconciliationStatus
    {
        Green,
        Red,
        Yellow,
        Pending
    }

    public record ApiCopyReconciliationRow
    {
        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }

        public bool HasMasterTrade { get; set; }
        public string? MasterStatus { get; set; }
        public decimal? MasterQty { get; set; }
        public decimal? MasterValue { get; set; }
        public decimal? MasterProfitAbs { get; set; }
        public decimal? MasterProfitPct { get; set; }
        public decimal? MasterFeesUsdt { get; set; }
        public bool MasterFeesApproximate { get; set; }
        public DateTime? MasterClosedAt { get; set; }
        public DateTime MasterCreatedAt { get; set; }

        public bool HasChildTrade { get; set; }
        public string? ChildStatus { get; set; }
        public decimal? ChildQty { get; set; }
        public decimal? ChildValue { get; set; }
        public decimal? ChildProfitAbs { get; set; }
        public decimal? ChildProfitPct { get; set; }
        public decimal? ChildFeesUsdt { get; set; }
        public DateTime? ChildClosedAt { get; set; }
        public DateTime ChildCreatedAt { get; set; }

        /// <summary>True when the Child side was closed independently on the exchange (e.g. a native
        /// TP/SL/Trailing-stop, or a manual close) rather than via a normal Master-mirrored exit.</summary>
        public bool ChildClosedIndependently { get; set; }

        public CopyReconciliationStatus Status { get; set; }
    }

    public record ApiCopyReconciliationPage
    {
        public IEnumerable<ApiCopyReconciliationRow> Items { get; set; } = [];
        public bool HasMore { get; set; }
    }
}
