using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiSignalPositionCandidate
    {
        public int SignalPositionId { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide Side { get; set; }
        public string OpenSourceRef { get; set; } = string.Empty;
        public DateTime OpenedAt { get; set; }
    }
}
