using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Indicators;

namespace CryptoManager.Net.Bots.Indicators;

/// <summary>A feature's values over a series: one per candle of its interval, known from that candle's end.</summary>
/// <param name="KnownAtUnix">End of each candle of the interval (open + interval), unix seconds, ascending.</param>
/// <param name="Values">The value per candle; null where it isn't available (warm-up not reached, no value).</param>
public sealed record FeatureSeries(FeatureDefinition Definition, long[] KnownAtUnix, double?[] Values)
{
    /// <summary>The last value known at <paramref name="timeUnix"/> (a candle that ended at or before it), or null.</summary>
    public double? ValueAt(long timeUnix)
    {
        var index = Array.BinarySearch(KnownAtUnix, timeUnix);
        if (index < 0)
        {
            index = ~index - 1;
        }

        return index >= 0 ? Values[index] : null;
    }

    /// <summary>When the first value becomes known; null if never.</summary>
    public DateTime? FirstAvailable
    {
        get
        {
            for (var i = 0; i < Values.Length; i++)
            {
                if (Values[i].HasValue)
                {
                    return DateTimeOffset.FromUnixTimeSeconds(KnownAtUnix[i]).UtcDateTime;
                }
            }

            return null;
        }
    }
}

/// <summary>
/// Computes features from 1m candles with <see cref="IndicatorMath"/> - once over the whole series (batch), so a
/// backtest pays the calculation once. The only place that maps a <see cref="FeatureDefinition"/> to the math.
/// </summary>
public static class IndicatorFeatures
{
    /// <summary>Version of the calculation - part of a run's key when it uses features. Raise it whenever a value can
    /// change (a formula, the warm-up, the aggregation).</summary>
    public const string Version = "1";

    public static FeatureSeries Compute(FeatureDefinition definition, CandleSeries minutes)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var candles = TimeframeAggregator.Aggregate(minutes, definition.Timeframe);
        var count = candles.Count;
        var seconds = (long)definition.Timeframe.Duration().TotalSeconds;
        var knownAt = new long[count];
        var close = new double[count];
        for (var i = 0; i < count; i++)
        {
            knownAt[i] = candles.OpenTimeUnix(i) + seconds;
            close[i] = (double)candles.Close(i);
        }

        var values = Raw(definition, candles, close);
        var available = new double?[count];
        if (definition.Kind == FeatureKind.Vwap)
        {
            // Exact once the data reaches back to the start of the value's day/week/month.
            var dataStart = minutes.Count > 0 ? minutes.FirstOpenTime!.Value : DateTime.MaxValue;
            for (var i = 0; i < count; i++)
            {
                if (IndicatorMath.GetPeriodStart(candles.OpenTime(i), definition.VwapPeriod!.Value) >= dataStart)
                {
                    available[i] = values[i];
                }
            }
        }
        else
        {
            for (var i = definition.WarmupCandles - 1; i < count; i++)
            {
                available[i] = values[i];
            }
        }

        return new FeatureSeries(definition, knownAt, available);
    }

    private static double?[] Raw(FeatureDefinition definition, CandleSeries candles, double[] close)
    {
        var p = definition.Periods;
        switch (definition.Kind)
        {
            case FeatureKind.Close:
                return close.Select(c => (double?)c).ToArray();
            case FeatureKind.Ema:
                return IndicatorMath.Ema(close, p[0]);
            case FeatureKind.Dema:
                return IndicatorMath.Dema(close, p[0]);
            case FeatureKind.Rsi:
                return IndicatorMath.Rsi(close, p[0]);
            case FeatureKind.Macd:
                var macd = IndicatorMath.Macd(close, p[0], p[1], p[2]);
                return definition.Output switch
                {
                    "line" => macd.Line,
                    "signal" => macd.Signal,
                    _ => macd.Histogram
                };
            case FeatureKind.Vwap:
            {
                var (times, high, low, volume) = Columns(candles);
                return IndicatorMath.PeriodicVwap(times, high, low, close, volume, definition.VwapPeriod!.Value);
            }
            case FeatureKind.WaveTrend:
            {
                var (_, high, low, _) = Columns(candles);
                var waveTrend = IndicatorMath.WaveTrend(high, low, close, p[0], p[1]);
                return definition.Output == "wt1" ? waveTrend.Wt1 : waveTrend.Wt2;
            }
            default:
                throw new NotSupportedException($"Feature kind {definition.Kind}.");
        }
    }

    private static (DateTime[] Times, double[] High, double[] Low, double[] Volume) Columns(CandleSeries candles)
    {
        var count = candles.Count;
        var times = new DateTime[count];
        var high = new double[count];
        var low = new double[count];
        var volume = new double[count];
        for (var i = 0; i < count; i++)
        {
            times[i] = candles.OpenTime(i);
            high[i] = (double)candles.High(i);
            low[i] = (double)candles.Low(i);
            volume[i] = (double)candles.Volume(i);
        }

        return (times, high, low, volume);
    }
}
