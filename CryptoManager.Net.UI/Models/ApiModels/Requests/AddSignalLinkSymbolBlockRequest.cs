using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class AddSignalLinkSymbolBlockRequest
    {
        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }
    }
}
