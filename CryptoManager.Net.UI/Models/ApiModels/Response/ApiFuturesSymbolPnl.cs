namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiFuturesSymbolPnl
    {
        public string Symbol { get; set; } = string.Empty;
        public decimal RealizedPnl { get; set; }
    }
}
