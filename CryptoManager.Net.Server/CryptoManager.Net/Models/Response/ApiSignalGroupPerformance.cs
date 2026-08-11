namespace CryptoManager.Net.Models.Response
{
    /// <summary>Realized-PnL-only performance for a single Child link - single-sided version of
    /// ApiCopyGroupPerformance (no Master* fields). Pct fields are return-on-notional, null when notional
    /// was zero rather than a misleading "0%".</summary>
    public record ApiSignalGroupPerformance
    {
        public int GroupId { get; set; }
        public decimal SinceStartAbs { get; set; }
        public decimal? SinceStartPct { get; set; }
        public decimal TodayAbs { get; set; }
        public decimal? TodayPct { get; set; }
        public decimal AvgDailyProfit { get; set; }
    }

    /// <summary>Daily cumulative realized PnL series - single-sided version of ApiCopyGroupPerformanceChart.
    /// Days with no closes repeat the prior cumulative value (a flat segment), so a paused stretch reads as
    /// a flat line, not a gap.</summary>
    public record ApiSignalGroupPerformanceChart
    {
        public int GroupId { get; set; }
        public DateTime[] Dates { get; set; } = Array.Empty<DateTime>();
        public decimal[] CumulativeAbs { get; set; } = Array.Empty<decimal>();
    }
}
