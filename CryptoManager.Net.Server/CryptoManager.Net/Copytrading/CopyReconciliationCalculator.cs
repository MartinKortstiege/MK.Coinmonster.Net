using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Models.Response;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Pure status-dot logic for the Copytrading reconciliation tabs (P&amp;L / Order History) - kept
    /// free of any DB/controller dependency so it's directly unit-testable. See
    /// CopyController.GetReconciliationPageAsync for where this is called from.
    /// </summary>
    public static class CopyReconciliationCalculator
    {
        /// <summary>Child's absolute profit within this fraction under Master's profit × Factor still counts
        /// as Green (confirmed with the user - "approximately equal").</summary>
        public const decimal ToleranceFraction = 0.10m;

        public static CopyReconciliationStatus ComputeStatus(bool hasMasterTrade, bool hasChildTrade, MasterTradeStatus? masterStatus, CopyTradeStatus? childStatus, decimal? masterProfitAbs, decimal? childProfitAbs, decimal factor)
        {
            if (!hasMasterTrade || !hasChildTrade)
                return CopyReconciliationStatus.Yellow;

            // Master has a real trade, but the Child's own mirror explicitly failed - a real, audit-worthy
            // problem distinct from "no Child trade found at all" (Yellow).
            if (childStatus is CopyTradeStatus.Rejected or CopyTradeStatus.Error or CopyTradeStatus.Cancelled)
                return CopyReconciliationStatus.Red;

            // Only reachable on the Order History tab (P&L only ever queries Closed rows to begin with) -
            // nothing to reconcile yet.
            if (masterStatus != MasterTradeStatus.Closed || childStatus != CopyTradeStatus.Closed)
                return CopyReconciliationStatus.Pending;

            var masterProfit = masterProfitAbs ?? 0m;
            var childProfit = childProfitAbs ?? 0m;
            var target = masterProfit * factor;
            var lowerBound = target - ToleranceFraction * Math.Abs(target);
            return childProfit >= lowerBound ? CopyReconciliationStatus.Green : CopyReconciliationStatus.Red;
        }
    }
}
