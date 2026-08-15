using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>How a SignalLink turns a signal (which often carries no quantity at all) into an actual
    /// order size on the Child - see ST-3 acceptance criteria. FromSignal requires the signal to carry its
    /// own QtySpec; a signal without one is rejected on a FromSignal-sized link (enforced at execution time,
    /// ST-4).</summary>
    public enum SignalLinkSizingMode
    {
        /// <summary>SizingValue is a fixed notional amount (in the Child's quote asset) per open.</summary>
        FixedNotional,
        /// <summary>SizingValue is a percentage of the Child account's own equity per open.</summary>
        EquityPercent,
        /// <summary>Use the signal's own QtySpec verbatim - SizingValue is unused/null for this mode.</summary>
        FromSignal
    }

    /// <summary>How SignalTradeExecutor.ExecuteOpenAsync places the entry order and resolves its reference
    /// price - Market is the default/only behavior existing links had before this field existed.</summary>
    public enum SignalLinkOrderType
    {
        /// <summary>Reference price always comes from the Child's live last price - a signal-carried EntryPrice
        /// is never used, even if the source captured one (see SignalTradeExecutor.ExecuteOpenAsync).</summary>
        Market,
        /// <summary>Reference price is the signal's own EntryPrice when present (falls back to live last price
        /// otherwise) and is used as the actual Limit order price.</summary>
        Limit
    }

    /// <summary>How SignalTradeExecutor applies leverage on a fresh Child entry - None (default) never calls
    /// SetLeverageAsync at all, identical to every link's behavior before this field existed.</summary>
    public enum SignalLinkLeverageMode
    {
        None,
        /// <summary>Always sets LeverageValue verbatim, regardless of anything the signal itself suggests.</summary>
        Fixed,
        /// <summary>Mirrors CopyTradeExecutor.ResolveDesiredLeverage's rule: the signal's own suggested
        /// leverage (Signal.Leverage) is used when present and it doesn't exceed LeverageValue; otherwise (no
        /// suggestion, or it exceeds the cap) LeverageValue wins - never risks going over the configured cap.</summary>
        MaxCap
    }

    [Index(nameof(SignalGroupId), nameof(ChildApiKeyId), IsUnique = true)]
    public class SignalLink
    {
        public int Id { get; set; }

        public int SignalGroupId { get; set; }
        public virtual SignalGroup SignalGroup { get; set; } = default!;

        public int ChildApiKeyId { get; set; }
        public virtual UserApiKey ChildApiKey { get; set; } = default!;

        public bool Enabled { get; set; } = true;

        public SignalLinkSizingMode SizingMode { get; set; }

        /// <summary>Required unless SizingMode is FromSignal (ST-3 acceptance criteria) - enforced in
        /// SignalController, not at the DB layer.</summary>
        [Precision(28, 8)]
        public decimal? SizingValue { get; set; }

        /// <summary>Signal-Trading's own risk cap (ST-5 enforces it) - a Signal-supplied SL further from
        /// entry than this percentage rejects the Open outright rather than capping it, deliberately
        /// stricter than Copytrading's own MaxSlPct (which caps a mirrored SL instead of rejecting the
        /// trade). Field only, no enforcement in S3 - execution lands in ST-4/ST-5.</summary>
        [Precision(9, 4)]
        public decimal? MaxSlDistancePct { get; set; }

        /// <summary>Rolling 24h cap on new Opens for this link (ST-5 enforces it). Null = unlimited.</summary>
        public int? DailyOpenLimit { get; set; }

        /// <summary>When true, an Open signal lands as PendingApproval instead of executing immediately
        /// (ST-5) - Close/PartialClose/ModifyTpSl always execute immediately regardless, for safety. Field
        /// only in S3, no enforcement yet.</summary>
        public bool ApprovalRequired { get; set; }

        /// <summary>Same role as CopyLink.RequiresManualSync - set by SignalReconciliationService (ST-6)
        /// when this link's live Child state diverges from what SignalTrades expects.</summary>
        public bool RequiresManualSync { get; set; }

        // --- ST-5 guard fields - same names/semantics as their CopyLink counterparts throughout ---

        public bool EquityGuardEnabled { get; set; }
        /// <summary>Loss threshold as a percentage of the Child account's total equity - whichever of this
        /// or EquityGuardMaxLossAbs is set AND breached first triggers SignalGuardService. Null = this
        /// trigger unused.</summary>
        [Precision(9, 4)]
        public decimal? EquityGuardMaxLossPct { get; set; }
        /// <summary>Loss threshold as an absolute USDT amount, summed across all of the Child's open
        /// positions for this link. Null = this trigger unused.</summary>
        [Precision(28, 8)]
        public decimal? EquityGuardMaxLossAbs { get; set; }
        /// <summary>The last warning tier (10 or 5) already sent for the CURRENT drawdown episode - see
        /// CopyLink.EquityGuardLastWarnedTier's own doc comment.</summary>
        public int? EquityGuardLastWarnedTier { get; set; }

        /// <summary>Blocks new Opens only (checked in SignalTradeExecutor.HandleOpenAsync next to Enabled) -
        /// Close/PartialClose/ModifyTpSl keep running normally regardless, same "exits always run" posture
        /// as CopyLink.CopyingStopped. Set automatically by SignalGuardService when its loss threshold is
        /// breached, or by SignalTradeExecutor when DailyOpenLimit is breached (both are one-way doors - no
        /// auto-resume, cleared manually by editing the link, same as CopyLink.CopyingStopped).</summary>
        public bool OpeningStopped { get; set; }

        public SignalLinkOrderType OrderType { get; set; } = SignalLinkOrderType.Market;

        public SignalLinkLeverageMode LeverageMode { get; set; } = SignalLinkLeverageMode.None;

        /// <summary>Required unless LeverageMode is None (enforced in SignalController, not at the DB layer) -
        /// the fixed leverage (Fixed mode) or the cap (MaxCap mode).</summary>
        [Precision(9, 2)]
        public decimal? LeverageValue { get; set; }

        public virtual List<SignalLinkSymbolBlock> SymbolBlocks { get; set; } = new List<SignalLinkSymbolBlock>();
    }
}
