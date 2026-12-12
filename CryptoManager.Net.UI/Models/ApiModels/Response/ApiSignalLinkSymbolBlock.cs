using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiSignalLinkSymbolBlock
    {
        public int Id { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
