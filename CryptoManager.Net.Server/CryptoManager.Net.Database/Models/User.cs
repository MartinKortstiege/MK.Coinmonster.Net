namespace CryptoManager.Net.Database.Models
{
    public class User
    {
        public int Id { get; set; }
        public string Email { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public bool EmailConfirmed { get; set; }
        public string? TelegramChatId { get; set; }
        /// <summary>Telegram "topic"/message_thread_id within TelegramChatId (a Forum-mode supergroup) that
        /// Alert-category Telegram messages (Equityguard warnings/triggers) get routed to - deliberately
        /// group-independent (every CopyGroup's alerts share this one topic) unlike
        /// CopyGroup.TelegramTopicId's per-group Close-category routing. Null = no topic, message goes to
        /// the chat's default/General thread (today's unchanged behavior).</summary>
        public string? TelegramAlertsTopicId { get; set; }
        public string? Username { get; set; }
        /// <summary>Plain image URL, not an upload - there is no file/blob storage in this project, so the
        /// avatar is whatever externally-hosted image the user links to (confirmed default choice).</summary>
        public string? AvatarUrl { get; set; }

        // Notification preferences, split by category (Info = routine events, Alert = needs-attention
        // events like Equityguard warnings) x channel. Defaults deliberately preserve today's actual
        // behavior for existing users rather than silently opting them into new notifications: Telegram
        // alerts already fire unconditionally today (admin-chat Copytrading journal alerts, and per-user
        // password-reset links when TelegramChatId is set) so NotifyAlertTelegram defaults true; nothing
        // else was ever sent before this feature, so the other three default false until the user opts in.
        public bool NotifyInfoEmail { get; set; }
        public bool NotifyInfoTelegram { get; set; }
        public bool NotifyAlertEmail { get; set; }
        public bool NotifyAlertTelegram { get; set; } = true;

        // Copytrading position-close notifications ("DOGEUSDT wurde geschlossen / Gewinn: 10,23$ / 3%").
        // Never sent before this feature existed, so both default false like NotifyInfo* - nobody gets
        // opted in silently.
        public bool NotifyCloseEmail { get; set; }
        public bool NotifyCloseTelegram { get; set; }

        public DateTime CreateTime { get; set; }
        public DateTime UpdateTime { get; set; }
        public DateTime? DeleteTime { get; set; }

        public List<UserApiKey> ApiKeys { get; set; } = new List<UserApiKey>();
        public List<UserOrder> Orders { get; set; } = new List<UserOrder>();
    }
}
