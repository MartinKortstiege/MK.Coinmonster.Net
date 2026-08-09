using MudBlazor;

namespace CryptoManager.Net.UI.Models
{
    /// <summary>Formatting/color helpers for the "Today vs ø day" / "Open risk vs ø day" ratios shown on
    /// CopyGroupStatsCard and the Copytrading overview's Aktionen/Performance/Kommando tabs - extracted so
    /// all four places agree on the same thresholds instead of drifting apart (mirrors CopySyncStatusDisplay's
    /// own reasoning for the sync-status icon/color/tooltip).</summary>
    public static class CopyGroupRatioDisplay
    {
        public static string FormatPct(decimal? pct) => pct == null ? string.Empty : pct.Value.ToString("+0.00;-0.00;0.00") + "%";

        public static string FormatRatio(decimal? ratio) => ratio == null ? "-" : Math.Abs(ratio.Value).ToString("0.0") + "x";

        public static Color RatioColor(decimal? ratio)
        {
            if (ratio == null)
                return Color.Default;

            var magnitude = Math.Abs(ratio.Value);
            return magnitude < 1m ? Color.Success : magnitude < 3m ? Color.Warning : Color.Error;
        }
    }
}
