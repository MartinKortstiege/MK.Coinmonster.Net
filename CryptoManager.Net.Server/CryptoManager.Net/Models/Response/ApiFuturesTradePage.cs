namespace CryptoManager.Net.Models.Response
{
    public record ApiFuturesTradePage
    {
        public IEnumerable<ApiFuturesTradeRow> Items { get; set; } = [];
        public bool HasMore { get; set; }
    }
}
