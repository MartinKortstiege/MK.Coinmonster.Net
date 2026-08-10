namespace CryptoManager.Net.Models.Response
{
    /// <summary>Daily cumulative realized PnL series for a single Futures account - single-series sibling of
    /// ApiCopyGroupPerformanceChart. Days with no closes repeat the prior cumulative value.</summary>
    public record ApiFuturesPerformanceChart
    {
        public int ApiKeyId { get; set; }
        public DateTime[] Dates { get; set; } = Array.Empty<DateTime>();
        public decimal[] CumulativeAbs { get; set; } = Array.Empty<decimal>();
    }
}
