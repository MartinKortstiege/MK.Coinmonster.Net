using System.Globalization;

namespace CoinMonsterMaui.Net.Services.Bots
{
    /// <summary>
    /// The backtest period of the panel's footer: either the last N days (chips 7/30/90/180/365) or an explicit
    /// calendar range. Days are whole UTC days; <see cref="Resolve"/> turns it into the [from, to) range a backtest
    /// loads (story DCA-4/DCA-5; up to <see cref="MaxDays"/>).
    /// </summary>
    public sealed record BacktestPeriod(int? Days, DateTime? From, DateTime? To)
    {
        public const int MaxDays = 365;

        public static IReadOnlyList<int> Presets { get; } = [7, 30, 90, 180, 365];

        public static BacktestPeriod Default { get; } = LastDays(30);

        public static BacktestPeriod LastDays(int days) => new(Math.Clamp(days, 1, MaxDays), null, null);

        /// <summary>Calendar range, both dates inclusive (UTC days), shortened to <see cref="MaxDays"/> from the end.</summary>
        public static BacktestPeriod Range(DateTime from, DateTime to)
        {
            var start = from.Date;
            var end = to.Date;
            if (end < start)
            {
                (start, end) = (end, start);
            }

            if ((end - start).TotalDays + 1 > MaxDays)
            {
                start = end.AddDays(-(MaxDays - 1));
            }

            return new BacktestPeriod(null, start, end);
        }

        /// <summary>"30d" for the chips, "01.10.–24.10.2026" for a calendar range.</summary>
        public string Label => Days is { } days
            ? $"{days}d"
            : $"{From!.Value.ToString("dd.MM.", CultureInfo.InvariantCulture)}–{To!.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)}";

        /// <summary>[from, to) in UTC: the last <see cref="Days"/> days up to the last full UTC hour, or the calendar
        /// range including its last day.</summary>
        /// <remarks>Ending at the full hour instead of "now" keeps a repeated run within the same hour on identical
        /// data - otherwise every minute adds a candle, the data fingerprint changes and a stored identical run is
        /// never found again (seen live).</remarks>
        public (DateTime From, DateTime To) Resolve(DateTime nowUtc)
        {
            if (Days is { } days)
            {
                var to = new DateTime(nowUtc.Ticks / TimeSpan.TicksPerHour * TimeSpan.TicksPerHour, DateTimeKind.Utc);
                return (to.AddDays(-days), to);
            }

            return (DateTime.SpecifyKind(From!.Value.Date, DateTimeKind.Utc), DateTime.SpecifyKind(To!.Value.Date.AddDays(1), DateTimeKind.Utc));
        }
    }
}
