using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public enum ApiFuturesTradeStatus
    {
        Open,
        Closed
    }

    public record ApiFuturesTradeRow
    {
        public int ApiKeyId { get; set; }
        public string ApiKeyName { get; set; } = string.Empty;
        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }
        public decimal Qty { get; set; }
        public decimal? Value { get; set; }
        public decimal? ProfitAbs { get; set; }
        public decimal? ProfitPct { get; set; }
        public decimal? OpenFee { get; set; }
        public decimal? CloseFee { get; set; }
        public DateTime? OpenTime { get; set; }
        public DateTime? CloseTime { get; set; }
        public ApiFuturesTradeStatus Status { get; set; }
    }

    public record ApiFuturesTradePage
    {
        public IEnumerable<ApiFuturesTradeRow> Items { get; set; } = [];
        public bool HasMore { get; set; }
    }
}
