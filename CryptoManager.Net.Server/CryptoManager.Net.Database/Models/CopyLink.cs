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

        /// <summary>UTC timestamp of the sweep that most recently set RequiresManualSync=true - null while
        /// RequiresManualSync is false. Set/cleared exclusively in PositionReconciliationService.
        /// SetRequiresManualSyncAsync, the single place the bool itself changes. Feeds CopySyncCalculator.
        /// ComputeAutoRecoveryTolerancePct so Automatic mode's price-improvement bar (IsAutomaticRecoveryFavorable)
        /// can relax the longer a link has been stuck waiting, instead of waiting forever for a price that may
        /// never come back - existing links start at null (0% tolerance, today's exact behavior) until the
        /// next sweep re-flags them.</summary>
        public DateTime? RequiresManualSyncSince { get; set; }

        // How this link recovers once RequiresManualSync is set - see CopyLinkRecoveryMode's own doc
        // comments. Defaults to Manual so every existing link keeps today's behavior unchanged.
        public CopyLinkRecoveryMode OutOfSyncRecoveryMode { get; set; } = CopyLinkRecoveryMode.Manual;

        /// <summary>
        /// Blocks new/enlarging entries only (checked in CopyTradeExecutor.HandleEntryFilledAsync next to
        /// Enabled) - unlike Enabled=false, exits and TP/SL keep running normally, so already-open positions
        /// wind down naturally via the Master's own future exits instead of being stuck unmanaged. Set
        /// automatically by EquityGuardService when its loss threshold is breached (never auto-cleared - the
        /// explicit ask is no auto-resume), or manually via the "stop copying" toggle (a distinct, later
        /// feature reusing this same flag).
        /// </summary>
        public bool CopyingStopped { get; set; }

        public bool EquityGuardEnabled { get; set; }
        /// <summary>Loss threshold as a percentage of the Child account's total equity - whichever of this
        /// or EquityGuardMaxLossAbs is set AND breached first triggers the guard. Null = this trigger unused.</summary>
        [Precision(9, 4)]
        public decimal? EquityGuardMaxLossPct { get; set; }
        /// <summary>Loss threshold as an absolute USDT amount, summed across all of the Child's open
        /// positions for this link. Null = this trigger unused.</summary>
        [Precision(28, 8)]
        public decimal? EquityGuardMaxLossAbs { get; set; }
        /// <summary>The last warning tier (10 or 5, meaning "within 10%/5% of the threshold") already sent
        /// for the CURRENT drawdown episode - prevents re-sending the same warning every poll cycle. Reset
        /// to null once the loss ratio recovers back away from the threshold, so a future approach warns
        /// again.</summary>
        public int? EquityGuardLastWarnedTier { get; set; }

        /// <summary>Immediate TP/SL applied to the Child's own entry price the moment its first fill on a
        /// brand-new position confirms (CopyTradeExecutor.ApplyDefaultTpSlFallbackAsync) - a percentage of
        /// the Child's entry, not the Master's. Purely a gap-filler for "no Master TP/SL yet": if the Master
        /// later sets its own TP/SL, HandleTpSlEventAsync unconditionally overwrites this, Master always wins.
        /// Null = no fallback (today's behavior - position stays unprotected until/unless the Master sets one).</summary>
        [Precision(9, 4)]
        public decimal? DefaultTpPct { get; set; }
        [Precision(9, 4)]
        public decimal? DefaultSlPct { get; set; }

        /// <summary>Leverage ceiling applied on a fresh Child entry (CopyTradeExecutor.TryApplyMaxLeverageAsync):
        /// the Child gets min(Master's current leverage, this value), so a Master briefly running higher
        /// leverage never exceeds what this link allows, but a lower Master leverage is still copied verbatim
        /// rather than always maxed out. Null = today's behavior - leverage is never inspected or set at all,
        /// the Child keeps whatever leverage it already has configured per symbol.</summary>
        [Precision(9, 2)]
        public decimal? MaxLeverage { get; set; }

        /// <summary>UI-only preference for the positions dashboard (CopytradingPositionsPage.razor): hides
        /// rows for a symbol that isn't tradable on this Child exchange at all (ApiCopyPosition.
        /// ChildSymbolTradable=false) when true. Purely cosmetic - doesn't affect copying/tracking behavior
        /// at all, persisted here (rather than browser-local state) so it's remembered per Child across
        /// sessions/devices, matching every other per-Child preference on this entity.</summary>
        public bool HideNonTradableSymbols { get; set; }

        public virtual List<CopyTrade> Trades { get; set; } = new List<CopyTrade>();
    }
}
