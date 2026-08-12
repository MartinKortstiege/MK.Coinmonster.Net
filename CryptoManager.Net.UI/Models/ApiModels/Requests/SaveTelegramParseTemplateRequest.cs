namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class SaveTelegramParseTemplateRequest
    {
        public int Order { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Pattern { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
    }
}
