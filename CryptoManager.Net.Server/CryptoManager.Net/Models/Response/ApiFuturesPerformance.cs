namespace CryptoManager.Net.Models.Response
{
    /// <summary>Realized-PnL-only performance for a single plain Futures account, computed from the
    /// FuturesTrade table (after FuturesTradeSyncService has caught it up) - single-sided sibling of
    /// ApiCopyGroupPerformance (no Master side, there's nothing to compare against).</summary>
    public record ApiFuturesPerformance
    {
        public int ApiKeyId { get; set; }
        public decimal SinceStartAbs { get; set; }
        public decimal? SinceStartPct { get; set; }
        public decimal TodayAbs { get; set; }
        public decimal? TodayPct { get; set; }
        public decimal AvgDailyProfit { get; set; }
    }
}
