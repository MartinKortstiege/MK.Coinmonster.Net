namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    /// <summary>Single-sided version of ApiCopyGroupPerformance (no Master* fields).</summary>
    public record ApiSignalGroupPerformance
    {
        public int GroupId { get; set; }
        public decimal SinceStartAbs { get; set; }
        public decimal? SinceStartPct { get; set; }
        public decimal TodayAbs { get; set; }
        public decimal? TodayPct { get; set; }
        public decimal AvgDailyProfit { get; set; }
    }

    /// <summary>Single-sided version of ApiCopyGroupPerformanceChart (no Master series).</summary>
    public record ApiSignalGroupPerformanceChart
    {
        public int GroupId { get; set; }
        public DateTime[] Dates { get; set; } = Array.Empty<DateTime>();
        public decimal[] CumulativeAbs { get; set; } = Array.Empty<decimal>();
    }
}
