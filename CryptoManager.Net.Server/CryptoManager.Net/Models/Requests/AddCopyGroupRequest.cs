using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Models.Requests
{
    public class AddCopyGroupRequest
    {
        public string Name { get; set; } = string.Empty;
        public int MasterAccountId { get; set; }
        public TradingMode MasterTradingMode { get; set; } = TradingMode.Spot;
    }
}
