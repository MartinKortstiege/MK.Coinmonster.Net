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

        /// <summary>The group-wide "traffic light" (all links in sync = Green, some out of sync but all
        /// Automatic-recovery = Yellow, at least one out-of-sync Manual-recovery link = Red) as of the last
        /// time a Telegram alert was actually sent for it - PositionReconciliationService.ReconcileSyncStatusAsync
        /// recomputes the live severity every sweep and only sends a new alert when it differs from this
        /// stored value, then updates it to match. Without this, every sweep that finds a link still (not
        /// newly) out of sync would re-alert - confirmed live as the source of Telegram warning spam: a Master
        /// that keeps trading an out-of-sync symbol re-triggers a "Rejected" journal entry on every attempt,
        /// which used to forward to Telegram unconditionally. Defaults to Green (enum 0) for both brand-new
        /// groups and existing rows after this column's migration - a group that's already Yellow/Red at
        /// deploy time sends one (otherwise-avoidable, but harmless) transition alert on the next sweep, then
        /// stays accurate from then on, same tradeoff CopyLink.RequiresManualSyncSince already accepted.</summary>
        public CopyGroupTelegramSyncSeverity LastTelegramSyncSeverity { get; set; }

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

    public enum CopyGroupTelegramSyncSeverity
    {
        Green,
        Yellow,
        Red
    }
}
