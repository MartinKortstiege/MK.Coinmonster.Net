namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class UpdateApiKeyRequest
    {
        public string Name { get; set; } = string.Empty;
        public string? Environment { get; set; }
        public string Key { get; set; } = string.Empty;
        public string Secret { get; set; } = string.Empty;
        public string? Pass { get; set; }
        public decimal? ForeignFeePct { get; set; }
    }
}
