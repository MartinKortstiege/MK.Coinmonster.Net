using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Database.Models
{
    public class CopyGroup
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        /// <summary>Telegram "topic"/message_thread_id within the owning User's TelegramChatId (a Forum-mode
        /// supergroup) that this group's Close-category notifications (position-closed "Gewinnmeldungen") get
        /// routed to. Null = no topic, message goes to the chat's default/General thread (today's unchanged
        /// behavior). Unlike User.TelegramAlertsTopicId this is per-group, not shared.</summary>
        public string? TelegramTopicId { get; set; }
        public CopyGroupStatus Status { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }

        public int UserId { get; set; }
        public virtual User User { get; set; } = default!;

        public int MasterAccountId { get; set; }
        public virtual UserApiKey MasterAccount { get; set; } = default!;

        /// <summary>
        /// Trading mode of the master account (Spot or PerpetualLinear for v1). Immutable after group
        /// creation — deliberately not exposed on UpdateCopyGroupRequest, since MasterTrackerService
        /// picks its tracker type from this value when the group is first activated.
        /// </summary>
        public TradingMode MasterTradingMode { get; set; } = TradingMode.Spot;

        public virtual List<CopyLink> Links { get; set; } = new List<CopyLink>();
    }

    public enum CopyGroupStatus
    {
        Active,
        Paused
    }
}
