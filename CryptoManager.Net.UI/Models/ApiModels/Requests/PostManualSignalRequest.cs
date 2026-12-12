namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class PostManualSignalRequest
    {
        public string Action { get; set; } = string.Empty;
        public string? RefSourceRef { get; set; }
        public string? Symbol { get; set; }
        public string? Side { get; set; }
        public decimal? EntryPrice { get; set; }
        public decimal? TpPrice { get; set; }
        public decimal? SlPrice { get; set; }
        public string QtySpecMode { get; set; } = "Unspecified";
        public decimal? QtySpecValue { get; set; }
    }
}
