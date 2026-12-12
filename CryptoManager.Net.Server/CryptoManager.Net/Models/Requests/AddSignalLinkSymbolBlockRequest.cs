using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Models.Requests
{
    public class AddSignalLinkSymbolBlockRequest
    {
        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }
    }
}
