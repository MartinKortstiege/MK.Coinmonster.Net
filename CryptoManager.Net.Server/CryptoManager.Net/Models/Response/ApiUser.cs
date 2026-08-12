namespace CryptoManager.Net.Models.Response
{
    public class ApiUser
    {
        public int Id { get; set; }
        public string Email { get; set; } = string.Empty;
        public string[] AuthenticatedExchanges { get; set; } = [];
        public string? Jwt { get; set; }
        public string? TelegramChatId { get; set; }
        public string? TelegramAlertsTopicId { get; set; }
        public string? Username { get; set; }
        public string? AvatarUrl { get; set; }
        public bool NotifyInfoEmail { get; set; }
        public bool NotifyInfoTelegram { get; set; }
        public bool NotifyAlertEmail { get; set; }
        public bool NotifyAlertTelegram { get; set; }
        public bool NotifyCloseEmail { get; set; }
        public bool NotifyCloseTelegram { get; set; }
    }
}
