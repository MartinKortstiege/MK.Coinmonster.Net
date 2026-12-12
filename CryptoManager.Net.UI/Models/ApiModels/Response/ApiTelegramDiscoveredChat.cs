namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    /// <summary>One chat seen during the TG-1 chat-setup-assistant's discover-chats poll - Type is Telegram's
    /// own chat.type ("private" | "group" | "supergroup" | "channel").</summary>
    public record ApiTelegramDiscoveredChat
    {
        public long ChatId { get; set; }
        public string Type { get; set; } = string.Empty;
        public string? Title { get; set; }
        public string? Username { get; set; }
    }
}
