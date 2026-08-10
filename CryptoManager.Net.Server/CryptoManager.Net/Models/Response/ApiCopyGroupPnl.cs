namespace CryptoManager.Net.Models.Response
{
    /// <summary>Live unrealized PnL summed across all open positions, fetched fresh from the exchange (no
    /// caching/persistence) - Master is fetched once, Child is summed across the group's Enabled links.
    /// Null when nothing could be fetched at all for that side (e.g. no open positions or every relevant
    /// client failed); PartialFailure is true when at least one child account's fetch failed but others
    /// still succeeded, so the total is a real (if incomplete) sum rather than silently wrong.</summary>
    public record ApiCopyGroupPnl
    {
        public int GroupId { get; set; }
        public decimal? MasterUnrealizedPnl { get; set; }
        public decimal? ChildUnrealizedPnl { get; set; }
        public bool PartialFailure { get; set; }
    }
}
