using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiCopyPosition
    {
        public string Symbol { get; set; } = string.Empty;
        public string BaseAsset { get; set; } = string.Empty;
        public string QuoteAsset { get; set; } = string.Empty;

        /// <summary>The Long/Short slot this row represents - needed by the Close/Sync buttons to tell the server which side to act on (Master and Child both run Hedge mode, so a symbol can have two independent rows open at once).</summary>
        public SharedPositionSide PositionSide { get; set; }

        public string MasterSide { get; set; } = string.Empty;
        public decimal MasterQty { get; set; }
        public decimal? MasterEntryPrice { get; set; }
        public decimal? MasterLeverage { get; set; }
        /// <summary>Cross/Isolated - null if unknown (e.g. the Bybit-native lookup failed).</summary>
        public SharedMarginMode? MasterMarginMode { get; set; }
        public decimal? MasterTpPrice { get; set; }
        public decimal? MasterSlPrice { get; set; }
        public decimal? MasterUnrealizedPnl { get; set; }

        public string ChildSide { get; set; } = string.Empty;
        public decimal ChildQty { get; set; }
        public decimal? ChildEntryPrice { get; set; }
        public decimal? ChildLeverage { get; set; }
        public decimal? ChildTpPrice { get; set; }
        public decimal? ChildSlPrice { get; set; }
        public decimal? ChildUnrealizedPnl { get; set; }

        public bool IsInSync { get; set; }

        /// <summary>False only when the Child doesn't hold this position yet and the symbol isn't tradable on the Child exchange at all - Copy should be disabled in that case; check the Detail history for the reason.</summary>
        public bool ChildSymbolTradable { get; set; } = true;

        /// <summary>Null when Active (normal copying), otherwise "SoftStop" (no new opens/TP-SL, closes still
        /// copied) or "Paused" (nothing copied at all) for this (symbol, side) - cycled via the row's stop
        /// button, independent of the whole link's Enabled/CopyingStopped state.</summary>
        public string? StopMode { get; set; }

        /// <summary>Set when the most recent copy attempt for this row was rejected by one of the link's
        /// optional copy-rules and can still be force-copied via the "Trotzdem kopieren" button - null for
        /// every other case (in sync, already open, or rejected for a different, non-rule reason).</summary>
        public int? ForceCopyableTradeId { get; set; }
        public string? ForceCopyReasonCode { get; set; }

        /// <summary>True when the Master no longer holds this exact (symbol, side) but the Child still has a
        /// tracked, open copy of it - most commonly a lost/missed exit event. The background reconciliation
        /// service auto-closes this after 3 consecutive confirmed sweeps if it can be closed at a profit;
        /// this flag reflects the live state immediately, not that 3x-confirmed threshold.</summary>
        public bool IsOrphaned { get; set; }

        /// <summary>The mirror image of IsOrphaned: the Master still holds this position, but it was closed
        /// independently on the exchange (e.g. a native TP/SL/Trailing-stop, or a manual close) and hasn't
        /// been re-entered since.</summary>
        public bool ChildClosedIndependently { get; set; }
    }
}
