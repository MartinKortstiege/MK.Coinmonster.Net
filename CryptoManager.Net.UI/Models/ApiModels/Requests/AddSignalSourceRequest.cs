namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class AddSignalSourceRequest
    {
        public string SourceType { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
        public Dictionary<string, string> Config { get; set; } = [];
    }
}
