using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Signals;

namespace CryptoManager.Net.Models.Response
{
    /// <summary>One open Signal-Trading position (Positionen tab) - the SignalTrade row merged with a live
    /// Child position snapshot. Single-sided by construction (no MasterQty/Master* fields at all - Signal-
    /// Trading has no Master leg to compare against, unlike ApiCopyPosition) - see the ST-6/ST-7 plan's
    /// Design-Entscheidung #7. ReconciliationStatus is computed live from this same snapshot via
    /// SignalReconciliationCalculator.Classify, not read back from SignalLink.RequiresManualSync - the page
    /// shows the current comparison, the same way SignalReconciliationService's own sweep does.</summary>
    public record ApiSignalPosition
    {
        public int SignalTradeId { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }
        public decimal Qty { get; set; }
        public decimal? EntryPrice { get; set; }
        public decimal? UnrealizedPnl { get; set; }
        public decimal? TpPrice { get; set; }
        public decimal? SlPrice { get; set; }
        public SignalReconciliationStatus ReconciliationStatus { get; set; }
    }
}
