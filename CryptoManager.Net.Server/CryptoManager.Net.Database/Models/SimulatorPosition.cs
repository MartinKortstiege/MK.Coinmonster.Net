using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>
    /// Simulated open-position state for one UserApiKey (Exchange="Simulator"), in either the Master or Child
    /// role - the same UserApiKeyId this row is keyed by is used regardless of which role the account plays,
    /// so SimulatorMasterEventSource's replay loop (writing the Master's own position) and
    /// SimulatorChildTradingClient (reading/writing whichever account it's constructed for) always observe
    /// the same state. This sharing matters specifically for PositionReconciliationService, which resolves
    /// the Master through IChildTradingClientFactory too, not only through IMasterEventSource - independent
    /// state here would desync its Master-vs-Child comparison and trigger spurious orphan/bootstrap logic.
    /// </summary>
    [Index(nameof(UserApiKeyId), nameof(Symbol), nameof(PositionSide), IsUnique = true)]
    public class SimulatorPosition
    {
        public int Id { get; set; }

        public int UserApiKeyId { get; set; }
        public virtual UserApiKey UserApiKey { get; set; } = default!;

        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }

        [Precision(28, 8)]
        public decimal Qty { get; set; }
        [Precision(28, 8)]
        public decimal AverageOpenPrice { get; set; }
        [Precision(28, 8)]
        public decimal? TakeProfitPrice { get; set; }
        [Precision(28, 8)]
        public decimal? StopLossPrice { get; set; }
        [Precision(9, 2)]
        public decimal? Leverage { get; set; }

        public DateTime UpdatedAt { get; set; }
    }
}
