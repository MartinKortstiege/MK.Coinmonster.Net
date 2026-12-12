namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiTelegramParseTemplate
    {
        public int Id { get; set; }
        public int Order { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Pattern { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public bool Enabled { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
