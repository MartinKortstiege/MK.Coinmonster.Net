namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiTelegramRecentMessage
    {
        public DateTime Timestamp { get; set; }
        public string EventType { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
    }
}
