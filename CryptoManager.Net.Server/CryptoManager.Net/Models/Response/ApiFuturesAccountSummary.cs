namespace CryptoManager.Net.Models.Response
{
    /// <summary>One tile on the Futures dashboard overview - static account info only (live balance data is
    /// fetched per-tile separately, same "list first, load live data lazily" pattern the Copytrading group
    /// list already uses).</summary>
    public record ApiFuturesAccountSummary
    {
        public int ApiKeyId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Exchange { get; set; } = string.Empty;
        public string Environment { get; set; } = string.Empty;
    }
}
