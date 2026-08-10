using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Models.Response
{
    /// <summary>Menu-level, at-a-glance summary of a group's Copytrading health - lets a user with several
    /// groups see which one(s) need attention without opening each one. Priority order: a Paused group is
    /// always Paused regardless of link state; otherwise driven by CopyLink.RequiresManualSync (already
    /// maintained by PositionReconciliationService, no live exchange call needed here) and
    /// CopyLinkRecoveryMode across the group's Enabled links - "Automatic" only when ALL the relevant links
    /// are Automatic (a group with a mix of Manual/Automatic links doesn't get a false "fully handled"
    /// checkmark).</summary>
    public enum CopyGroupSyncStatus
    {
        Paused,
        OutOfSyncManual,
        OutOfSyncAutomatic,
        InSyncManual,
        InSyncAutomatic
    }

    public record ApiCopyGroup
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public CopyGroupStatus Status { get; set; }
        public int MasterAccountId { get; set; }
        public string MasterAccountLabel { get; set; } = string.Empty;
        public string MasterAccountExchange { get; set; } = string.Empty;
        public CryptoExchange.Net.SharedApis.TradingMode MasterTradingMode { get; set; }
        public int ChildCount { get; set; }
        public CopyGroupSyncStatus SyncStatus { get; set; }
        public int OutOfSyncLinksCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
    }
}
