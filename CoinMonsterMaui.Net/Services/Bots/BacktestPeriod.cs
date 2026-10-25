using System.Globalization;

namespace CoinMonsterMaui.Net.Services.Bots
{
    /// <summary>
    /// The backtest period of the panel's footer: either the last N days (chips 7/30/90/180/365) or a fixed
    /// [<see cref="From"/>, <see cref="To"/>) in UTC - whole days from the calendar, or minute-exact from the chart's
    /// candle context menu ("Bot Startzeitpunkt/Endzeitpunkt festlegen"). <see cref="Resolve"/> turns it into the range
    /// a backtest loads (story DCA-4/DCA-5; up to <see cref="MaxDays"/>).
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

            return Between(start, end.AddDays(1));
        }

        /// <summary>Exactly [<paramref name="fromUtc"/>, <paramref name="toUtc"/>), shortened to <see cref="MaxDays"/>
        /// from the end.</summary>
        public static BacktestPeriod Between(DateTime fromUtc, DateTime toUtc)
        {
            var from = DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc);
            var to = DateTime.SpecifyKind(toUtc, DateTimeKind.Utc);
            if (to < from)
            {
                (from, to) = (to, from);
            }

            return new BacktestPeriod(null, to - from > MaxSpan ? to - MaxSpan : from, to);
        }

        /// <summary>Starts at <paramref name="startUtc"/> (a candle's open time). The current end stays if it lies
        /// after it; otherwise the period keeps its length, but ends at the latest now.</summary>
        public BacktestPeriod WithStart(DateTime startUtc, DateTime nowUtc)
        {
            var (from, to) = Resolve(nowUtc);
            var end = to > startUtc ? to : Min(startUtc + (to - from), nowUtc);
            if (end <= startUtc)
            {
                end = startUtc.AddMinutes(1);
            }

            return new BacktestPeriod(null, DateTime.SpecifyKind(startUtc, DateTimeKind.Utc), DateTime.SpecifyKind(Min(end, startUtc + MaxSpan), DateTimeKind.Utc));
        }

        /// <summary>Ends at <paramref name="endUtc"/> (a candle's close time). The current start stays if it lies
        /// before it; otherwise the period keeps its length.</summary>
        public BacktestPeriod WithEnd(DateTime endUtc, DateTime nowUtc)
        {
            var (from, to) = Resolve(nowUtc);
            return Between(from < endUtc ? from : endUtc - (to - from), endUtc);
        }

        /// <summary>"30d" for the chips, "01.10.–24.10.2026" for whole days, "25.09. 14:00–03.10.2026 18:00 UTC" for a
        /// range picked on the chart.</summary>
        public string Label => Days is { } days
            ? $"{days}d"
            : From!.Value.TimeOfDay == TimeSpan.Zero && To!.Value.TimeOfDay == TimeSpan.Zero
                ? $"{From.Value.ToString("dd.MM.", CultureInfo.InvariantCulture)}–{To.Value.AddDays(-1).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)}"
                : $"{From.Value.ToString("dd.MM. HH:mm", CultureInfo.InvariantCulture)}–{To!.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)} UTC";

        /// <summary>[from, to) in UTC: the last <see cref="Days"/> days up to the last full UTC hour, or the fixed range.</summary>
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

            return (DateTime.SpecifyKind(From!.Value, DateTimeKind.Utc), DateTime.SpecifyKind(To!.Value, DateTimeKind.Utc));
        }

        private static TimeSpan MaxSpan => TimeSpan.FromDays(MaxDays);

        private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    }
}
