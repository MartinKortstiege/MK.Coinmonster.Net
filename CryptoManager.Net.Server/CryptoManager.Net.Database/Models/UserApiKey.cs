using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    public class UserApiKey
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Environment { get; set; }
        public string Exchange { get; set; } = string.Empty;
        public string Key { get; set; } = string.Empty;
        public string Secret { get; set; } = string.Empty;
        public string? Pass { get; set; }
        public bool Invalid { get; set; }
        public bool IsDefault { get; set; }

        /// <summary>"Fremdgebühr" - a profit-share cut taken by a third party operating this account (e.g. a
        /// signal-provider/AI-bot running trades on this Master account against a percentage of profit).
        /// Null/0 = no fee, today's behavior unchanged. Applied read-time only (ProfitFeeCalculator.Apply)
        /// wherever this account's own REALIZED PnL is aggregated/displayed - reduces only positive values
        /// (a real loss stays a real loss), never mutates the persisted RealizedPnl columns themselves
        /// (FuturesTrade/MasterTrade/CopyTrade) so reconciliation/audit logic keeps comparing real fills.</summary>
        [Precision(9, 4)]
        public decimal? ForeignFeePct { get; set; }

        public int UserId { get; set; }
        public virtual User User { get; set; } = default!;
    }
}
