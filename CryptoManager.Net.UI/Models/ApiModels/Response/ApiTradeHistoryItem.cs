namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public class ApiTradeHistoryItem
    {
        public int Number { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public string Instrument { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string OrderType { get; set; } = string.Empty;
        public string Direction { get; set; } = string.Empty;
        public decimal? Leverage { get; set; }
        public decimal Amount { get; set; }
        public decimal UsdtValue { get; set; }
        public decimal? FilledPrice { get; set; }
        public string FilledType { get; set; } = string.Empty;
        public decimal? TradingFeeUsdt { get; set; }
        public DateTime? Opened { get; set; }
        public DateTime? Closed { get; set; }
        public DateTime? TransactionTime { get; set; }
        public string TransactionId { get; set; } = string.Empty;
        public decimal? ProfitPercent { get; set; }
        public decimal? ProfitUsdt { get; set; }
    }
}
