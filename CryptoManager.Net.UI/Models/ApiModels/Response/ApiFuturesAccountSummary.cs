namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiFuturesAccountSummary
    {
        public int ApiKeyId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Exchange { get; set; } = string.Empty;
        public string Environment { get; set; } = string.Empty;
    }
}
