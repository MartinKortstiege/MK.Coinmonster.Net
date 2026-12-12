using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Models.Response
{
    public record ApiCopyPosition
    {
        public string Symbol { get; set; } = string.Empty;
        public string BaseAsset { get; set; } = string.Empty;
        public string QuoteAsset { get; set; } = string.Empty;

        /// <summary>
        /// The Long/Short slot this row represents - Master and Child both run Hedge mode, so a symbol can
        /// have two independent rows (one per side) open at once. Required by the Close/Sync endpoints to
        /// disambiguate which side to act on; MasterSide/ChildSide below are display-only strings that can
        /// each be empty when only one side of the pair holds a position.
        /// </summary>
        public SharedPositionSide PositionSide { get; set; }

        public string MasterSide { get; set; } = string.Empty;
        public decimal MasterQty { get; set; }
        public decimal? MasterEntryPrice { get; set; }
        public decimal? MasterLeverage { get; set; }
        /// <summary>
        /// Cross/Isolated - not part of CryptoExchange.Net's exchange-agnostic SharedPosition at all (the
        /// shared GetPositionsAsync call silently drops Bybit's own TradeMode field during mapping), fetched
        /// separately via IChildTradingClient.GetPositionMarginModesAsync (Bybit-native call). Null if that
        /// call failed or returned nothing for this (symbol, side).
        /// </summary>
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

        /// <summary>
        /// False only when the Child doesn't hold this position yet AND the symbol isn't (or isn't
        /// currently) tradable on the Child exchange at all - reported live: FILUSDT couldn't be manually
        /// copied because it wasn't listed there, which otherwise only surfaced as an opaque order-placement
        /// failure after clicking Copy. Always true once the Child already holds the position (a symbol
        /// with an open position obviously trades there).
        /// </summary>
        public bool ChildSymbolTradable { get; set; } = true;

        /// <summary>Null when Active (no CopyLinkSymbolBlock row - everything copied normally), otherwise
        /// "SoftStop" or "Paused" (CopySymbolStopMode.ToString()) reflecting the row's current Mode for this
        /// exact (link, symbol, side) - see CopyTradeExecutor.GetSymbolStopModeAsync. Independent of
        /// CopyLink.CopyingStopped, which does an all-or-nothing block link-wide.</summary>
        public string? StopMode { get; set; }

        /// <summary>Set when the most recent CopyTrade for this (link, symbol, side) was rejected by one of
        /// the link's optional copy-rules (RuleEvaluator/RuleCode) and is still eligible for the "Trotzdem
        /// kopieren" (Force Copy) override - CopyController.ForceCopyAsync's id parameter. Null otherwise
        /// (including for every other rejection reason, e.g. DailyLimit - those aren't force-copyable).</summary>
        public int? ForceCopyableTradeId { get; set; }
        public string? ForceCopyReasonCode { get; set; }

        /// <summary>True when the Master no longer holds this exact (symbol, side) but a tracked CopyTrade
        /// for it is still Copied on the Child - most commonly a lost/missed exit event. This is the same
        /// live-snapshot signal PositionReconciliationService's own orphan check uses, just surfaced
        /// immediately here rather than only after its 3-consecutive-sweep confirmation (see
        /// CopyJournalEventType.OrphanedPositionDetected) - the background safety net is deliberately more
        /// cautious before auto-closing, this flag is purely for faster human visibility on the dashboard.</summary>
        public bool IsOrphaned { get; set; }

        /// <summary>The mirror image of IsOrphaned: the Master still holds this exact (symbol, side), but the
        /// most recent CopyTrade for it was closed independently on the exchange (CopyTrade.
        /// ClosedIndependentlyOfMaster - e.g. a native TP/SL/Trailing-stop set directly there, or a manual
        /// close), and no newer Copied trade has re-established sync since. Clears itself automatically once
        /// a fresh entry (e.g. via Automatic recovery) creates a new Copied CopyTrade for this pair.</summary>
        public bool ChildClosedIndependently { get; set; }
    }
}
