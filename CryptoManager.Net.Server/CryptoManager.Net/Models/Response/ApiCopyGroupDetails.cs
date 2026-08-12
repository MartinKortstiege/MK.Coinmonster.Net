using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Models.Response
{
    public record ApiCopyGroupDetails
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public CopyGroupStatus Status { get; set; }
        public int MasterAccountId { get; set; }
        public string? TelegramTopicId { get; set; }
        public string MasterAccountLabel { get; set; } = string.Empty;
        public string MasterAccountExchange { get; set; } = string.Empty;
        public CryptoExchange.Net.SharedApis.TradingMode MasterTradingMode { get; set; }
        public int ChildCount { get; set; }
        public CopyGroupSyncStatus SyncStatus { get; set; }
        public int OutOfSyncLinksCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        public List<ApiCopyLink> Links { get; set; } = new List<ApiCopyLink>();
    }
}
