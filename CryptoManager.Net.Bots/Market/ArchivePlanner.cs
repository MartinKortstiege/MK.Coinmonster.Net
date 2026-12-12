using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Market;

/// <summary>
/// Pure planning for archive downloads (D1): which month/day files cover the missing ranges, and where a symbol's
/// archive starts and ends. The existence checks are passed in, so the searches are testable without HTTP.
/// </summary>
public static class ArchivePlanner
{
    /// <summary>How far back the search for the newest daily file goes before giving up (exchange outage).</summary>
    public const int MaxDaysBack = 7;

    /// <summary>
    /// Files covering <paramref name="missing"/>: a month file for every month that ended before
    /// <paramref name="currentMonthStart"/> (the whole month is fetched even if only a part is missing - one file, and
    /// the store marks the whole month as covered), a day file for every day of the running month.
    /// </summary>
    /// <remarks>Monthly files appear ~2 days after the month ends - the caller falls back to <see cref="DaysOf"/> when
    /// a month file is not there yet.</remarks>
    public static IReadOnlyList<ArchiveFile> PlanFiles(IEnumerable<TimeRange> missing, DateTime currentMonthStart)
    {
        var files = new List<ArchiveFile>();
        foreach (var range in CoverageCalculator.Merge(missing))
        {
            foreach (var month in MonthsOf(range))
            {
                if (month.End <= currentMonthStart)
                {
                    Add(files, month);
                    continue;
                }

                var from = range.From > month.Start ? range.From : month.Start;
                var to = range.To < month.End ? range.To : month.End;
                foreach (var day in DaysOf(new TimeRange(from, to)))
                {
                    Add(files, day);
                }
            }
        }

        return files;
    }

    /// <summary>
    /// Days of a month file without a single candle, from its first candle's day up to the month's end (or
    /// <paramref name="end"/>) - to be fetched as daily files. Seen live: Binance's monthly mark price file of June 2026
    /// lacks the 29th, the daily file has it. Days before the first candle are the listing, not a hole.
    /// </summary>
    public static IReadOnlyList<ArchiveFile> MissingDays(ArchiveFile month, IReadOnlyList<Candle> candles, DateTime end)
    {
        if (candles.Count == 0)
        {
            return [];
        }

        var present = candles.Select(c => ArchiveFile.Day(c.OpenTime).Start).ToHashSet();
        var to = month.End < end ? month.End : end;
        return DaysOf(new TimeRange(ArchiveFile.Day(candles[0].OpenTime).Start, to)).Where(day => !present.Contains(day.Start)).ToList();
    }

    /// <summary>The month files touching <paramref name="range"/>.</summary>
    public static IReadOnlyList<ArchiveFile> MonthsOf(TimeRange range)
    {
        var months = new List<ArchiveFile>();
        for (var month = ArchiveFile.Month(range.From); month.Start < range.To; month = ArchiveFile.Month(month.End))
        {
            months.Add(month);
        }

        return months;
    }

    /// <summary>The day files touching <paramref name="range"/>.</summary>
    public static IReadOnlyList<ArchiveFile> DaysOf(TimeRange range)
    {
        var days = new List<ArchiveFile>();
        for (var day = ArchiveFile.Day(range.From); day.Start < range.To; day = ArchiveFile.Day(day.End))
        {
            days.Add(day);
        }

        return days;
    }

    /// <summary>
    /// End (exclusive) of the published data: the end of the newest day file, searched from yesterday back
    /// (<see cref="MaxDaysBack"/> days); null when there is none - the symbol has no archive.
    /// </summary>
    public static async Task<DateTime?> FindEndAsync(Func<ArchiveFile, Task<bool>> exists, DateTime nowUtc)
    {
        var today = ArchiveFile.Day(nowUtc);
        for (var back = 1; back <= MaxDaysBack; back++)
        {
            var day = ArchiveFile.Day(today.Start.AddDays(-back));
            if (await exists(day))
            {
                return day.End;
            }
        }

        return null;
    }

    /// <summary>
    /// The symbol's first file: binary search over the month files from <paramref name="archiveStart"/> to the last
    /// complete month (after a listing every complete month has its file), or - for a symbol listed only within the
    /// last months - over the day files. Null when there is no file at all before <paramref name="end"/>.
    /// </summary>
    /// <param name="end">Exclusive end of the published data (<see cref="FindEndAsync"/>).</param>
    public static async Task<ArchiveFile?> FindFirstAsync(Func<ArchiveFile, Task<bool>> exists, DateTime archiveStart, DateTime end)
    {
        var lastDay = ArchiveFile.Day(end.AddDays(-1));
        var lastMonth = ArchiveFile.Month(ArchiveFile.Month(lastDay.Start).Start.AddDays(-1));

        // The previous month's file is published ~2 days late - then the one before is the newest.
        var newestMonth = lastMonth;
        if (newestMonth.Start >= archiveStart && !await exists(newestMonth))
        {
            newestMonth = ArchiveFile.Month(newestMonth.Start.AddDays(-1));
        }

        if (newestMonth.Start >= archiveStart && await exists(newestMonth))
        {
            var months = MonthsBetween(ArchiveFile.Month(archiveStart).Start, newestMonth.Start);
            return months[await LowerBoundAsync(months, exists)];
        }

        // No month file: listed within the last month or two - search the days since then.
        var dayFrom = newestMonth.Start > archiveStart ? newestMonth.Start : ArchiveFile.Month(archiveStart).Start;
        var days = DaysOf(new TimeRange(dayFrom, lastDay.End)).ToList();
        if (days.Count == 0 || !await exists(days[^1]))
        {
            return null;
        }

        return days[await LowerBoundAsync(days, exists)];
    }

    private static List<ArchiveFile> MonthsBetween(DateTime first, DateTime last)
    {
        var months = new List<ArchiveFile>();
        for (var month = ArchiveFile.Month(first); month.Start <= last; month = ArchiveFile.Month(month.End))
        {
            months.Add(month);
        }

        return months;
    }

    /// <summary>Index of the first file that exists - the last one is known to exist.</summary>
    private static async Task<int> LowerBoundAsync(IReadOnlyList<ArchiveFile> files, Func<ArchiveFile, Task<bool>> exists)
    {
        var lo = 0;
        var hi = files.Count - 1;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (await exists(files[mid]))
            {
                hi = mid;
            }
            else
            {
                lo = mid + 1;
            }
        }

        return lo;
    }

    private static void Add(List<ArchiveFile> files, ArchiveFile file)
    {
        if (!files.Contains(file))
        {
            files.Add(file);
        }
    }
}
