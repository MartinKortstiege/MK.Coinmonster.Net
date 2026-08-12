namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiTelegramDiscoveredTopic
    {
        public long ThreadId { get; set; }
        public string? LastMessageText { get; set; }
        public DateTime LastSeenAt { get; set; }
    }
}
