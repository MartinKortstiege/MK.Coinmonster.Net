using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    [Index(nameof(CopyGroupId), nameof(ChildAccountId), IsUnique = true)]
    public class CopyLink
    {
        public int Id { get; set; }

        public int CopyGroupId { get; set; }
        public virtual CopyGroup CopyGroup { get; set; } = default!;

        public int ChildAccountId { get; set; }
        public virtual UserApiKey ChildAccount { get; set; } = default!;

        [Precision(18, 8)]
        public decimal Factor { get; set; } = 1.0m;

        [Precision(9, 4)]
        public decimal? MinProfitRatePct { get; set; }
        [Precision(28, 8)]
        public decimal? MinProfitAmount { get; set; }
        [Precision(9, 4)]
        public decimal? MaxSlPct { get; set; }
        [Precision(9, 4)]
        public decimal? TrailingSlPct { get; set; }

        public bool Enabled { get; set; } = true;

        // Set by PositionReconciliationService when this link's live Child position diverges from
        // Master*Factor by more than the sync threshold. While true, HandleEntryFilledAsync blocks new/
        // enlarging entries for this link (exits and TP/SL always run regardless - safety over strict
        // "don't touch it"). Cleared automatically once a sweep finds it back in sync, or manually via the
        // "Copy" (sync) endpoint.
        public bool RequiresManualSync { get; set; }

        public virtual List<CopyTrade> Trades { get; set; } = new List<CopyTrade>();
    }
}
