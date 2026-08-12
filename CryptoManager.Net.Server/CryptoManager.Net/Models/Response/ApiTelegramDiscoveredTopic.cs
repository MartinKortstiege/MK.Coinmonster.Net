namespace CryptoManager.Net.Models.Response
{
    /// <summary>One distinct Telegram "topic" (message_thread_id) seen recently within the user's configured
    /// TelegramChatId - the Telegram-Themen feature's discovery wizard result, mirrors TG-1's
    /// ApiTelegramDiscoveredChat but scoped to threads within an already-known chat instead of chats
    /// themselves.</summary>
    public record ApiTelegramDiscoveredTopic
    {
        public long ThreadId { get; set; }
        public string? LastMessageText { get; set; }
        public DateTime LastSeenAt { get; set; }
    }
}
