using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Features;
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
    /// change (a formula, the warm-up, the aggregation). 2 (DCA-20): POC and anchored VWAP.</summary>
    public const string Version = "2";

    /// <param name="hours">DCA-20: 1h candles of the whole history for an anchored VWAP (<see cref="FeatureDefinition.NeedsHourlyHistory"/>);
    /// null = the minutes aggregated (only their span).</param>
    public static FeatureSeries Compute(FeatureDefinition definition, CandleSeries minutes, CandleSeries? hours = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return definition.Lag == 0 ? ComputeCurrent(definition, minutes, hours) : Lagged(ComputeCurrent(definition.Current, minutes, hours), definition);
    }

    /// <summary>The value <c>Lag</c> candles earlier, known at the same candle ends as the current one.</summary>
    public static FeatureSeries Lagged(FeatureSeries current, FeatureDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (!current.Definition.Equals(definition.Current))
        {
            throw new ArgumentException($"{current.Definition} is not the current value of {definition}.", nameof(current));
        }

        var count = current.Values.Length;
        var values = new double?[count];
        for (var i = definition.Lag; i < count; i++)
        {
            values[i] = current.Values[i - definition.Lag];
        }

        return new FeatureSeries(definition, current.KnownAtUnix, values);
    }

    private static FeatureSeries ComputeCurrent(FeatureDefinition definition, CandleSeries minutes, CandleSeries? hours)
    {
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

        switch (definition.Kind)
        {
            case FeatureKind.Poc:
                return new FeatureSeries(definition, knownAt, LastCompletedPoc(definition, minutes, knownAt));
            case FeatureKind.AnchoredVwap:
            {
                // The value of the last finished hour at each candle end (an hour's value is known from its end on).
                var hourly = AnchoredVwapHourly(definition, hours ?? TimeframeAggregator.Aggregate(minutes, FeatureTimeframe.H1));
                return new FeatureSeries(definition, knownAt, knownAt.Select(hourly.ValueAt).ToArray());
            }
        }

        var values = Raw(definition, candles, close);
        var available = new double?[count];
        if (definition.Kind == FeatureKind.Vwap)
        {
            // Exact once the data reaches back to the start of the value's day/week/month.
            var dataStart = minutes.Count > 0 ? minutes.FirstOpenTime!.Value : DateTime.MaxValue;
            var period = ResetPeriod(definition.VwapPeriod!.Value);
            for (var i = 0; i < count; i++)
            {
                if (IndicatorMath.GetPeriodStart(candles.OpenTime(i), period) >= dataStart)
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

    /// <summary>POC of the last UTC day/week that had ended at each candle end - from the 1m candles of that period, only
    /// when the data covers it completely.</summary>
    private static double?[] LastCompletedPoc(FeatureDefinition definition, CandleSeries minutes, long[] knownAt)
    {
        var (times, high, low, volume) = Columns(minutes);
        var close = new double[minutes.Count];
        for (var i = 0; i < minutes.Count; i++)
        {
            close[i] = (double)minutes.Close(i);
        }

        var at = knownAt.Select(t => DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime).ToArray();
        return VolumeProfile.LastCompletedPeriodPoc(times, high, low, close, volume, ResetPeriod(definition.VwapPeriod!.Value), at);
    }

    /// <summary>The anchored VWAP per hour, known at each hour's end - over the whole 1h history (the ATH of all of it,
    /// swing anchors from their confirmation on).</summary>
    private static FeatureSeries AnchoredVwapHourly(FeatureDefinition definition, CandleSeries hours)
    {
        var (_, high, low, volume) = Columns(hours);
        var count = hours.Count;
        var close = new double[count];
        var knownAt = new long[count];
        var seconds = (long)hours.Interval.TotalSeconds;
        for (var i = 0; i < count; i++)
        {
            close[i] = (double)hours.Close(i);
            knownAt[i] = hours.OpenTimeUnix(i) + seconds;
        }

        var values = definition.Anchor switch
        {
            AvwapAnchor.Ath => IndicatorMath.AllTimeHighAnchoredVwap(high, low, close, volume),
            AvwapAnchor.SwingLow => IndicatorMath.ConfirmedSwingAnchoredVwap(high, low, close, volume, definition.Periods[0]).FromLastSwingLow,
            _ => IndicatorMath.ConfirmedSwingAnchoredVwap(high, low, close, volume, definition.Periods[0]).FromLastSwingHigh
        };
        return new FeatureSeries(definition, knownAt, values);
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
                return IndicatorMath.PeriodicVwap(times, high, low, close, volume, ResetPeriod(definition.VwapPeriod!.Value));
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

    private static IndicatorMath.VwapResetPeriod ResetPeriod(VwapPeriod period) => period switch
    {
        VwapPeriod.Day => IndicatorMath.VwapResetPeriod.Day,
        VwapPeriod.Week => IndicatorMath.VwapResetPeriod.Week,
        _ => IndicatorMath.VwapResetPeriod.Month
    };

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
