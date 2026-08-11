using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    public enum SignalPositionStatus
    {
        Open,
        Closed
    }

    /// <summary>Signal-Trading's group-level position bookkeeping - mirrors MasterTrade's role (one row per
    /// open/close lifecycle, group-wide, independent of any SignalLink/Child). Resolved exactly once per
    /// signal by SignalEngineService's group worker, before link fan-out - see SignalCorrelator for how a
    /// Close/PartialClose/ModifyTpSl signal is matched back to the SignalPosition its Open created.</summary>
    [Index(nameof(SignalGroupId), nameof(Symbol), nameof(Side), nameof(Status))]
    [Index(nameof(SignalGroupId), nameof(OpenSourceRef))]
    public class SignalPosition
    {
        public int Id { get; set; }

        public int SignalGroupId { get; set; }
        public virtual SignalGroup SignalGroup { get; set; } = default!;

        /// <summary>The Open signal's own SourceRef - later signals reference this position either directly
        /// via Signal.RefSourceRef or via SignalCorrelator's youngest-open-position fallback.</summary>
        public string OpenSourceRef { get; set; } = string.Empty;

        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide Side { get; set; }

        public SignalPositionStatus Status { get; set; }

        public DateTime OpenedAt { get; set; }
        public DateTime? ClosedAt { get; set; }

        public virtual List<SignalTrade> Trades { get; set; } = new List<SignalTrade>();
    }
}
