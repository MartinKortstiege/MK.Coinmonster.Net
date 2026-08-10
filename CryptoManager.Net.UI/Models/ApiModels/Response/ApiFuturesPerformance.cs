namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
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
