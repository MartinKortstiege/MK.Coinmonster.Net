namespace CryptoManager.Net.Models.Response
{
    /// <summary>One day of realized PnL for a single Child link, non-cumulative (unlike
    /// ApiCopyGroupPerformanceChart's running totals) - only days with at least one close are included, a
    /// missing date means no data, not zero.</summary>
    public record ApiCopyChildCalendarDay
    {
        public DateTime Date { get; set; }
        public decimal RealizedPnl { get; set; }
    }
}
