using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Models.Response
{
    public enum ApiFuturesTradeStatus
    {
        Open,
        Closed
    }

    /// <summary>One row in the P&amp;L / Order History tabs for a single, plain Futures account - this
    /// account's own trade history, not a Master/Child reconciliation (there's no other side to compare
    /// against). P&amp;L tab: Closed rows only. Order History tab: Closed rows plus this account's
    /// currently-open positions (Status = Open, ProfitAbs is the position's live unrealized PnL, CloseTime
    /// null) - the same "closed-only vs closed+open" split CopyController's reconciliation endpoints use.</summary>
    public record ApiFuturesTradeRow
    {
        // Populated for both the single-account and the combined "Gesamt" (multi-account) endpoints - always
        // set (even for a single-account call) so the merged Gesamt table and the regular per-account table
        // can share one row-rendering code path without a null-check, mirroring how ApiFuturePosition already
        // always carries its own ApiKeyId/ApiKeyName for provenance.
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
}
