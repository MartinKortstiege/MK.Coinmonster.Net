namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public class ApiFuturePosition
    {
        public int ApiKeyId { get; set; }
        public string ApiKeyName { get; set; } = string.Empty;
        public string Exchange { get; set; } = string.Empty;
        public string PositionId { get; set; } = string.Empty;
        public string TradingMode { get; set; } = string.Empty;
        public string PositionSide { get; set; } = string.Empty;
        public string MarginMode { get; set; } = string.Empty;
        public decimal PositionSize { get; set; }
        public decimal? AverageOpenPrice { get; set; }
        public decimal? UnrealizedPnl { get; set; }
        public decimal? LiquidationPrice { get; set; }
        public decimal? Leverage { get; set; }
        public DateTime? UpdateTime { get; set; }
        public decimal? Cost { get; set; }
        public decimal? Breakeven { get; set; }
        public decimal? TpPrice { get; set; }
        public decimal? SlPrice { get; set; }
        public decimal? RealizedPnl { get; set; }
        public decimal? TrailingTpActivationPrice { get; set; }
        public decimal? TrailingTpDistance { get; set; }
        public decimal? Price { get; set; }
    }
}
