using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    public enum CopyLinkRecoveryMode
    {
        /// <summary>Today's behavior: entries stay blocked until the user manually clicks Copy.</summary>
        Manual,
        /// <summary>Entries stay blocked too, but CopyTradeExecutor opportunistically re-syncs to the full
        /// target size on the next Master entry event whose price would improve (never worsen) the Child's
        /// resulting average entry price - see CopyTradeExecutor.EvaluateAutomaticRecoveryAsync.</summary>
        Automatic
    }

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

        // How this link recovers once RequiresManualSync is set - see CopyLinkRecoveryMode's own doc
        // comments. Defaults to Manual so every existing link keeps today's behavior unchanged.
        public CopyLinkRecoveryMode OutOfSyncRecoveryMode { get; set; } = CopyLinkRecoveryMode.Manual;

        public virtual List<CopyTrade> Trades { get; set; } = new List<CopyTrade>();
    }
}
