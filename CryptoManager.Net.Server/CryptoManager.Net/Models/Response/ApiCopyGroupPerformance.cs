namespace CryptoManager.Net.Models.Response
{
    /// <summary>Realized-PnL-only performance (no unrealized/floating PnL - see Phase 1's separate
    /// ApiCopyGroupPnl for that). Pct fields are return-on-notional (RealizedPnl / Σ(EntryPrice × Qty) for
    /// the same trades), null when notional was zero rather than a misleading "0%".</summary>
    public record ApiCopyGroupPerformance
    {
        public int GroupId { get; set; }
        public decimal MasterSinceStartAbs { get; set; }
        public decimal? MasterSinceStartPct { get; set; }
        public decimal MasterTodayAbs { get; set; }
        public decimal? MasterTodayPct { get; set; }
        public decimal MasterAvgDailyProfit { get; set; }
        public decimal ChildSinceStartAbs { get; set; }
        public decimal? ChildSinceStartPct { get; set; }
        public decimal ChildTodayAbs { get; set; }
        public decimal? ChildTodayPct { get; set; }
        public decimal ChildAvgDailyProfit { get; set; }
    }
}
