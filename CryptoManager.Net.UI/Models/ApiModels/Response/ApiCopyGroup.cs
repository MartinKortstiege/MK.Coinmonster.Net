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

    public record ApiCopyGroup
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public CopyGroupStatus Status { get; set; }
        public int MasterAccountId { get; set; }
        public string MasterAccountLabel { get; set; } = string.Empty;
        public TradingMode MasterTradingMode { get; set; }
        public int ChildCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
    }
}
