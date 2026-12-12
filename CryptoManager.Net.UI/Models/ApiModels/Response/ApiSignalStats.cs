namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiSignalRejectReasonStat
    {
        public string ReasonCode { get; set; } = string.Empty;
        public int Count { get; set; }
        public decimal RatePct { get; set; }
    }

    /// <summary>Group/link-level Signal-Trading statistics (ST-6/ST-7 acceptance criteria #4).</summary>
    public record ApiSignalStats
    {
        public int GroupId { get; set; }
        public int? SignalLinkId { get; set; }
        public decimal? CorrelationHitRatePct { get; set; }
        public int CorrelationTotalCount { get; set; }
        public decimal? AvgSlippagePct { get; set; }
        public int TotalOpenAttempts { get; set; }
        public IEnumerable<ApiSignalRejectReasonStat> RejectReasonBreakdown { get; set; } = [];
    }
}
