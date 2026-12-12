using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Models.Response
{
    /// <summary>A pending Open awaiting a human decision (ST-5) - enough of the frozen Signal/SignalTrade to
    /// render an Approve/Reject row without the UI needing to parse SignalJson itself.</summary>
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
