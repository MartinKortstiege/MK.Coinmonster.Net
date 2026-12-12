using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Models.Response
{
    public record ApiSignalLinkSymbolBlock
    {
        public int Id { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
