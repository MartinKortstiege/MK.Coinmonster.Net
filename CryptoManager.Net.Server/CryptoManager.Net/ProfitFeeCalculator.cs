namespace CryptoManager.Net
{
    /// <summary>
    /// Applies a per-account "Fremdgebühr" (UserApiKey.ForeignFeePct) profit-share cut to a realized PnL
    /// value - reduces only positive values (a genuine gain), leaves a loss (or exactly zero) untouched,
    /// since this represents a fee taken out of profit, not a blanket PnL multiplier. Read-time only - never
    /// mutates the persisted RealizedPnl columns (FuturesTrade/MasterTrade/CopyTrade) themselves; those stay
    /// the raw numbers reconciliation/audit logic needs (see CopyController.BuildReconciliationRow, which
    /// deliberately feeds CopyReconciliationCalculator.ComputeStatus the raw value and only fee-adjusts what
    /// gets displayed).
    /// </summary>
    public static class ProfitFeeCalculator
    {
        public static decimal Apply(decimal realizedPnl, decimal? feePct)
            => realizedPnl > 0m && feePct is > 0m ? realizedPnl * (1m - feePct.Value / 100m) : realizedPnl;
    }
}
