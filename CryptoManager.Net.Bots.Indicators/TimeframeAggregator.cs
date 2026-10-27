using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Features;

namespace CryptoManager.Net.Bots.Indicators;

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
