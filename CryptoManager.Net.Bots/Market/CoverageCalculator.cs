namespace CryptoManager.Net.Bots.Market;

/// <summary>A half-open time range [From, To).</summary>
public readonly record struct TimeRange(DateTime From, DateTime To)
{
    public bool IsEmpty => To <= From;

    public TimeSpan Duration => IsEmpty ? TimeSpan.Zero : To - From;
}

/// <summary>
/// Pure range arithmetic for gap-filling downloads (story DCA-2): which parts of a requested range are not covered
/// yet, and how to cut a range into request windows that fit an exchange's page limit.
/// </summary>
public static class CoverageCalculator
{
    /// <summary>Sorted, merged ranges - overlapping and touching ranges become one.</summary>
    public static IReadOnlyList<TimeRange> Merge(IEnumerable<TimeRange> ranges)
    {
        var merged = new List<TimeRange>();
        foreach (var range in ranges.Where(r => !r.IsEmpty).OrderBy(r => r.From))
        {
            if (merged.Count > 0 && range.From <= merged[^1].To)
            {
                var last = merged[^1];
                merged[^1] = last with { To = range.To > last.To ? range.To : last.To };
            }
            else
            {
                merged.Add(range);
            }
        }

        return merged;
    }

    /// <summary>The parts of <paramref name="requested"/> not covered by any of <paramref name="covered"/>, ascending.</summary>
    public static IReadOnlyList<TimeRange> Missing(TimeRange requested, IEnumerable<TimeRange> covered)
    {
        var missing = new List<TimeRange>();
        if (requested.IsEmpty)
        {
            return missing;
        }

        var cursor = requested.From;
        foreach (var range in Merge(covered))
        {
            if (range.To <= cursor)
            {
                continue;
            }

            if (range.From >= requested.To)
            {
                break;
            }

            if (range.From > cursor)
            {
                missing.Add(new TimeRange(cursor, range.From));
            }

            cursor = range.To;
            if (cursor >= requested.To)
            {
                break;
            }
        }

        if (cursor < requested.To)
        {
            missing.Add(new TimeRange(cursor, requested.To));
        }

        return missing;
    }

    /// <summary>
    /// Cuts <paramref name="range"/> into ascending request windows of at most (<paramref name="maxItemsPerRequest"/> − 1)
    /// steps each. One step shorter than the page limit on purpose: whether an exchange treats the window's end as
    /// inclusive (→ max. items) or exclusive (→ max. − 1 items), the answer always fits one page, and the next
    /// window starts exactly at the previous end.
    /// </summary>
    public static IReadOnlyList<TimeRange> SplitIntoWindows(TimeRange range, TimeSpan step, int maxItemsPerRequest)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(step, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxItemsPerRequest, 2);

        var windows = new List<TimeRange>();
        var length = step * (maxItemsPerRequest - 1);
        for (var from = range.From; from < range.To; from += length)
        {
            var to = from + length;
            windows.Add(new TimeRange(from, to < range.To ? to : range.To));
        }

        return windows;
    }

    /// <summary>Rounds down to a multiple of <paramref name="step"/> (UTC, from the Unix epoch).</summary>
    public static DateTime Floor(DateTime time, TimeSpan step)
    {
        var utc = DateTime.SpecifyKind(time, DateTimeKind.Utc);
        var ticks = utc.Ticks - DateTime.UnixEpoch.Ticks;
        return new DateTime(DateTime.UnixEpoch.Ticks + ticks - ((ticks % step.Ticks) + step.Ticks) % step.Ticks, DateTimeKind.Utc);
    }
}
