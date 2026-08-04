using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>Simulated running balance for one UserApiKey (Exchange="Simulator"), Master or Child role -
    /// backs SimulatorChildTradingClient.GetAccountBalanceSummaryAsync/GetTotalEquityAsync for dashboard
    /// display. Deliberately simple (no per-asset breakdown) - Phase 1 doesn't model funding/fees.</summary>
    [Index(nameof(UserApiKeyId), IsUnique = true)]
    public class SimulatorBalance
    {
        public int Id { get; set; }

        public int UserApiKeyId { get; set; }
        public virtual UserApiKey UserApiKey { get; set; } = default!;

        [Precision(28, 8)]
        public decimal Equity { get; set; }
        [Precision(28, 8)]
        public decimal WalletBalance { get; set; }
        [Precision(28, 8)]
        public decimal AvailableMargin { get; set; }

        public DateTime UpdatedAt { get; set; }
    }
}
