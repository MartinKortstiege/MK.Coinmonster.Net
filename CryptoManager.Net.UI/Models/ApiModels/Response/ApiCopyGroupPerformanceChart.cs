namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiCopyGroupPerformanceChart
    {
        public int GroupId { get; set; }
        public DateTime[] Dates { get; set; } = Array.Empty<DateTime>();
        public decimal[] MasterCumulativeAbs { get; set; } = Array.Empty<decimal>();
        public decimal[] ChildCumulativeAbs { get; set; } = Array.Empty<decimal>();
    }
}
