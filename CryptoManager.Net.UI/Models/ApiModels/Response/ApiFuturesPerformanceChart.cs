namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiFuturesPerformanceChart
    {
        public int ApiKeyId { get; set; }
        public DateTime[] Dates { get; set; } = Array.Empty<DateTime>();
        public decimal[] CumulativeAbs { get; set; } = Array.Empty<decimal>();
    }
}
