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

    public record ApiCopyGroup
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public CopyGroupStatus Status { get; set; }
        public int MasterAccountId { get; set; }
        public string MasterAccountLabel { get; set; } = string.Empty;
        public TradingMode MasterTradingMode { get; set; }
        public int ChildCount { get; set; }
        public CopyGroupSyncStatus SyncStatus { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
    }
}
