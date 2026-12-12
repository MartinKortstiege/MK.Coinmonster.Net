using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    /// <summary>Mirrors SignalReconciliationStatus (server, CryptoManager.Net.Signals) - duplicated here
    /// since the UI project can't reference the server project, same convention as this file's
    /// CopyReconciliationStatus mirror.</summary>
    public enum SignalReconciliationStatus
    {
        InSync,
        Diverged,
        BookkeepingClosed
    }

    /// <summary>One open Signal-Trading position (Positionen tab) - single-sided, no Master* fields (unlike
    /// ApiCopyPosition - Signal-Trading has no Master leg and no Sync action).</summary>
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
