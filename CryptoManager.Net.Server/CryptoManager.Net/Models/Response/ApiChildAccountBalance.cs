namespace CryptoManager.Net.Models.Response
{
    /// <summary>Live account-level balance snapshot for a single Child account, fetched fresh from the
    /// exchange (no caching/persistence) - see ICopyFeeHistoryClient/GetPnlHistoryAsync for the same
    /// live-fetch convention. Available is false (all other fields default) when the exchange call itself
    /// failed - callers must not treat that as "all zero".</summary>
    public record ApiChildAccountBalance
    {
        public bool Available { get; set; }
        public decimal? Equity { get; set; }
        public decimal? WalletBalance { get; set; }
        public decimal? AvailableMargin { get; set; }
        public decimal? UnrealizedPnl { get; set; }
        public int ActivatedCoins { get; set; }
    }
}
