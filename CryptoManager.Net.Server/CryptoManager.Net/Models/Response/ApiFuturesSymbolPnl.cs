namespace CryptoManager.Net.Models.Response
{
    /// <summary>Realized PnL summed per symbol for a single Futures account within the requested period,
    /// ordered descending by absolute value - the P&amp;L-per-coin bar list.</summary>
    public record ApiFuturesSymbolPnl
    {
        public string Symbol { get; set; } = string.Empty;
        public decimal RealizedPnl { get; set; }
    }
}
