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

        public virtual List<SignalLinkSymbolBlock> SymbolBlocks { get; set; } = new List<SignalLinkSymbolBlock>();
    }
}
