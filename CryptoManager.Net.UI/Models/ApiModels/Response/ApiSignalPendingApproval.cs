using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiSignalPendingApproval
    {
        public int Id { get; set; }
        public int SignalTradeId { get; set; }
        public int SignalLinkId { get; set; }
        public string ChildApiKeyLabel { get; set; } = string.Empty;
        public string Symbol { get; set; } = string.Empty;
        public SharedOrderSide Side { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
    }
}
