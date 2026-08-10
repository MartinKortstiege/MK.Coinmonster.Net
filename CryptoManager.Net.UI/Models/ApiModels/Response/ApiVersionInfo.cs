namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiVersionInfo
    {
        public string ServerVersion { get; set; } = string.Empty;
        public string DatabaseVersion { get; set; } = string.Empty;
    }
}
