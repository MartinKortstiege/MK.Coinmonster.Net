namespace CryptoManager.Net.Signals
{
    public enum SignalReconciliationStatus
    {
        /// <summary>The Child position exists and its live TP/SL matches what the SignalTrade row expects
        /// (within tolerance).</summary>
        InSync,
        /// <summary>The Child position exists but its live TP/SL differs from what the SignalTrade row
        /// expects - SignalReconciliationService flags SignalLink.RequiresManualSync but never corrects it
        /// itself (see that class's doc comment for why).</summary>
        Diverged,
        /// <summary>The Child position is gone entirely while the SignalTrade row still says Copied - pure
        /// bookkeeping, the row gets marked Closed with no order placed.</summary>
        BookkeepingClosed
    }

    /// <summary>
    /// Pure status-dot logic for Signal-Trading reconciliation - kept free of any DB/exchange-client
    /// dependency so it's directly unit-testable, same role as CopyReconciliationCalculator.ComputeStatus
    /// plays for Copytrading. Called both by SignalReconciliationService's own sweep and by the Positions
    /// page's live per-row status dot (see the ST-6/ST-7 plan's Design-Entscheidung #7 - the page shows a
    /// live comparison, not just the service's last-written flag).
    /// </summary>
    public static class SignalReconciliationCalculator
    {
        /// <summary>Same relative tolerance PositionReconciliationService.TpSlMatches uses - absorbs an
        /// exchange rounding a submitted trigger price to its own tick size.</summary>
        public const decimal TpSlToleranceFraction = 0.001m;

        public static SignalReconciliationStatus Classify(bool childPositionExists, decimal? expectedTp, decimal? actualTp, decimal? expectedSl, decimal? actualSl)
        {
            if (!childPositionExists)
                return SignalReconciliationStatus.BookkeepingClosed;

            if (!TpSlMatches(expectedTp, actualTp) || !TpSlMatches(expectedSl, actualSl))
                return SignalReconciliationStatus.Diverged;

            return SignalReconciliationStatus.InSync;
        }

        /// <summary>Some exchanges (confirmed: Bybit) report a TP/SL price as 0 rather than null when none is
        /// set - same normalization PositionReconciliationService.TpSlMatches applies.</summary>
        private static bool TpSlMatches(decimal? expected, decimal? actual)
        {
            var normalizedActual = actual is null or <= 0m ? null : actual;
            if (expected == null && normalizedActual == null)
                return true;
            if (expected == null || normalizedActual == null)
                return false;

            return Math.Abs(normalizedActual.Value - expected.Value) / expected.Value <= TpSlToleranceFraction;
        }
    }
}
