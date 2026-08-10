namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public enum CopyGroupStatus
    {
        Active,
        Paused
    }

    // Names must match the server's CryptoExchange.Net.SharedApis.TradingMode string-enum values.
    public enum TradingMode
    {
        Spot,
        PerpetualLinear,
        DeliveryLinear,
        PerpetualInverse,
        DeliveryInverse
    }

    // Mirrors the server's CryptoManager.Net.Models.Response.CopyGroupSyncStatus - menu-level summary of a
    // group's Copytrading health, see NavMenu.razor for the icon rendering.
    public enum CopyGroupSyncStatus
    {
        Paused,
        OutOfSyncManual,
        OutOfSyncAutomatic,
        InSyncManual,
        InSyncAutomatic
    }

    /// <summary>Fields shared by ApiCopyGroup (list view) and ApiCopyGroupDetails (single-group view) that
    /// CopyGroupStatsCard.razor needs - lets the same card component be fed by either endpoint's result
    /// without duplicating the component per page.</summary>
    public interface ICopyGroupSummary
    {
        int Id { get; }
        string Name { get; }
        CopyGroupStatus Status { get; }
        string MasterAccountLabel { get; }
        string MasterAccountExchange { get; }
        TradingMode MasterTradingMode { get; }
        int ChildCount { get; }
        CopyGroupSyncStatus SyncStatus { get; }
        int OutOfSyncLinksCount { get; }
    }

    public record ApiCopyGroup : ICopyGroupSummary
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public CopyGroupStatus Status { get; set; }
        public int MasterAccountId { get; set; }
        public string MasterAccountLabel { get; set; } = string.Empty;
        public string MasterAccountExchange { get; set; } = string.Empty;
        public TradingMode MasterTradingMode { get; set; }
        public int ChildCount { get; set; }
        public CopyGroupSyncStatus SyncStatus { get; set; }
        public int OutOfSyncLinksCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
    }
}
