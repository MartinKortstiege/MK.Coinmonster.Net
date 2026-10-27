using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Indicators;

/// <summary>The interval a feature is computed on - built from the 1m candles (<see cref="TimeframeAggregator"/>).</summary>
public enum FeatureTimeframe
{
    M1,
    M5,
    M15,
    H1,
    H4,
    D1
}

public static class FeatureTimeframes
{
    public static IReadOnlyList<FeatureTimeframe> All { get; } = Enum.GetValues<FeatureTimeframe>();

    public static TimeSpan Duration(this FeatureTimeframe timeframe) => timeframe switch
    {
        FeatureTimeframe.M1 => TimeSpan.FromMinutes(1),
        FeatureTimeframe.M5 => TimeSpan.FromMinutes(5),
        FeatureTimeframe.M15 => TimeSpan.FromMinutes(15),
        FeatureTimeframe.H1 => TimeSpan.FromHours(1),
        FeatureTimeframe.H4 => TimeSpan.FromHours(4),
        _ => TimeSpan.FromDays(1)
    };

    /// <summary>"1m", "5m", "15m", "1h", "4h", "1d" - the part after "@" of a feature name.</summary>
    public static string Label(this FeatureTimeframe timeframe) => timeframe switch
    {
        FeatureTimeframe.M1 => "1m",
        FeatureTimeframe.M5 => "5m",
        FeatureTimeframe.M15 => "15m",
        FeatureTimeframe.H1 => "1h",
        FeatureTimeframe.H4 => "4h",
        _ => "1d"
    };

    public static bool TryParse(string label, out FeatureTimeframe timeframe)
    {
        foreach (var candidate in All)
        {
            if (candidate.Label() == label)
            {
                timeframe = candidate;
                return true;
            }
        }

        timeframe = default;
        return false;
    }
}

/// <summary>
/// Higher intervals from 1m candles: a bucket starts at a multiple of its interval since 1970-01-01 UTC (days at 00:00
/// UTC, 4h at 00/04/08/… UTC - like the exchanges), open of its first candle, highest high, lowest low, close of its last
/// candle, summed volume. Minutes missing in the data are simply missing in the bucket; a bucket without any minute
/// doesn't exist. A bucket's value is known only from its END on (its open time + interval), never earlier.
/// </summary>
public static class TimeframeAggregator
{
    /// <exception cref="ArgumentException">The candles are not 1m.</exception>
    public static CandleSeries Aggregate(CandleSeries minutes, FeatureTimeframe timeframe)
    {
        ArgumentNullException.ThrowIfNull(minutes);
        if (minutes.Interval != TimeSpan.FromMinutes(1))
        {
            throw new ArgumentException($"1m candles expected, got {minutes.Interval}.", nameof(minutes));
        }

        if (timeframe == FeatureTimeframe.M1)
        {
            return minutes;
        }

        var seconds = (long)timeframe.Duration().TotalSeconds;
        var buckets = new List<Candle>(minutes.Count / (int)(seconds / 60) + 2);
        var i = 0;
        while (i < minutes.Count)
        {
            var bucket = minutes.OpenTimeUnix(i) / seconds;
            var open = minutes.Open(i);
            var high = minutes.High(i);
            var low = minutes.Low(i);
            var close = minutes.Close(i);
            var volume = minutes.Volume(i);
            i++;
            while (i < minutes.Count && minutes.OpenTimeUnix(i) / seconds == bucket)
            {
                high = Math.Max(high, minutes.High(i));
                low = Math.Min(low, minutes.Low(i));
                close = minutes.Close(i);
                volume += minutes.Volume(i);
                i++;
            }

            buckets.Add(new Candle(DateTimeOffset.FromUnixTimeSeconds(bucket * seconds).UtcDateTime, open, high, low, close, volume));
        }

        return CandleSeries.Create(buckets, timeframe.Duration());
    }
}
