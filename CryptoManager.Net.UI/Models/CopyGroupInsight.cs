using CryptoManager.Net.UI.Models.ApiModels.Response;

namespace CryptoManager.Net.UI.Models
{
    /// <summary>
    /// One CopyGroup plus the per-group Performance/Pnl calls CopyGroupStatsCard already makes independently
    /// per card - built once, up front, for the Copytrading overview's Aktionen/Performance/Kommando tabs so
    /// all three can rank/flag across every group without each re-fetching or re-deriving the same ratios.
    /// MasterForeignFeePct comes from a separate GetApiKeysAsync lookup (ForeignFeePct lives on the account,
    /// not on the group) - see CopytradingGroupsPage.razor's loading code for how it's resolved.
    /// </summary>
    public sealed class CopyGroupInsight
    {
        public required ApiCopyGroup Group { get; init; }
        public ApiCopyGroupPerformance? Performance { get; init; }
        public ApiCopyGroupPnl? Pnl { get; init; }
        public decimal? MasterForeignFeePct { get; init; }

        /// <summary>Positive = today outperforming the historical average day, negative = underperforming -
        /// same formula CopyGroupStatsCard already uses for its "Today vs ø day" tile.</summary>
        public decimal? TodayVsAvgDayRatio => Performance != null && Performance.ChildAvgDailyProfit != 0
            ? Performance.ChildTodayAbs / Math.Abs(Performance.ChildAvgDailyProfit)
            : null;

        /// <summary>How many "average days" of profit are currently exposed as unrealized PnL - same formula
        /// CopyGroupStatsCard already uses for its "Open risk vs ø day" tile.</summary>
        public decimal? OpenRiskVsAvgDayRatio => Performance != null && Pnl?.ChildUnrealizedPnl != null && Performance.ChildAvgDailyProfit != 0
            ? Pnl.ChildUnrealizedPnl.Value / Math.Abs(Performance.ChildAvgDailyProfit)
            : null;

        /// <summary>Whether this group currently has at least one condition worth surfacing on the Aktionen
        /// tab - out-of-sync links, a paused group, or a today-vs-average ratio bad enough to hit the shared
        /// "Error" threshold (CopyGroupRatioDisplay.RatioColor) while actually negative (a bad ratio from
        /// unusually GOOD performance isn't an action item).</summary>
        public bool NeedsAttention =>
            Group.OutOfSyncLinksCount > 0 ||
            Group.Status == CopyGroupStatus.Paused ||
            (TodayVsAvgDayRatio is < 0 && CopyGroupRatioDisplay.RatioColor(TodayVsAvgDayRatio) == MudBlazor.Color.Error);
    }
}
