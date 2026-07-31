namespace CryptoManager.Net.Models.Response
{
    /// <summary>Daily cumulative realized PnL series for the requested period - days with no closes repeat
    /// the prior cumulative value (a flat segment), so a paused stretch reads as a flat line, not a gap.</summary>
    public record ApiCopyGroupPerformanceChart
    {
        public int GroupId { get; set; }
        public DateTime[] Dates { get; set; } = Array.Empty<DateTime>();
        public decimal[] MasterCumulativeAbs { get; set; } = Array.Empty<decimal>();
        public decimal[] ChildCumulativeAbs { get; set; } = Array.Empty<decimal>();
    }
}
