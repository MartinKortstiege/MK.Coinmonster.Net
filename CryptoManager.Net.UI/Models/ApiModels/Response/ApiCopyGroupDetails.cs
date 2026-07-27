namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiCopyGroupDetails
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public CopyGroupStatus Status { get; set; }
        public int MasterAccountId { get; set; }
        public string MasterAccountLabel { get; set; } = string.Empty;
        public string MasterAccountExchange { get; set; } = string.Empty;
        public TradingMode MasterTradingMode { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        public List<ApiCopyLink> Links { get; set; } = new List<ApiCopyLink>();
    }
}
