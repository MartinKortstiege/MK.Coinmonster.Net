using System.Globalization;

namespace CoinMonsterMaui.Net.Components.Bots
{
    /// <summary>de-CH display formatting for the bot panel (story DCA-5, AK 6) - "1’234.56", never a decimal comma.</summary>
    public static class BotFormat
    {
        public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("de-CH");

        public static string Money(decimal value) => value.ToString("N2", Culture);

        public static string Percent(decimal value) => value.ToString("0.##", Culture);

        public static string Quantity(decimal value) => value.ToString("0.########", Culture);

        /// <summary>Signed with an explicit "+" - for profits.</summary>
        public static string SignedMoney(decimal value) => value.ToString("+#,##0.00;−#,##0.00;0.00", Culture);

        public static string SignedPercent(decimal value) => value.ToString("+0.##;−0.##;0", Culture) + " %";

        /// <summary>"2 T 4 h", "3 h 12 min", "45 min".</summary>
        public static string Duration(TimeSpan value) => value.TotalDays >= 1
            ? $"{(int)value.TotalDays} T {value.Hours} h"
            : value.TotalHours >= 1 ? $"{(int)value.TotalHours} h {value.Minutes} min" : $"{Math.Max(0, (int)value.TotalMinutes)} min";

        /// <summary>Local time, "24.10.2026 14:05"; "–" for no time (a stored run without data has no period).</summary>
        public static string Time(DateTime utc) => utc == default ? "–" : utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Culture);

        public static string Date(DateTime utc) => utc == default ? "–" : utc.ToLocalTime().ToString("dd.MM.yyyy", Culture);

        /// <summary>A price with as many decimals as the symbol's tick size has.</summary>
        public static string Price(decimal value, decimal tickSize) => value.ToString("N" + Decimals(tickSize), Culture);

        public static int Decimals(decimal step)
        {
            if (step <= 0)
            {
                return 2;
            }

            // Dividing by 1.000… drops trailing zeros (0.10 -> 0.1); the scale is then the number of decimals.
            var normalized = step / 1.000000000000000000000000000000000m;
            return (decimal.GetBits(normalized)[3] >> 16) & 0xFF;
        }
    }
}
