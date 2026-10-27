using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Optimization;

namespace CryptoManager.Net.Bots.Indicators.Tests;

/// <summary>Seeded 1m test candles.</summary>
internal static class Minutes
{
    public static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>A random walk from 50 000 (±0.08 % per minute, wicks, random volume) - each candle opens at the
    /// previous close. <paramref name="skip"/> leaves those minute indices out (data gaps).</summary>
    public static CandleSeries RandomWalk(int count, ulong seed = 1, DateTime? start = null, Func<int, bool>? skip = null)
    {
        var random = new DeterministicRandom(seed);
        var candles = new List<Candle>(count);
        var price = 50_000m;
        var t0 = start ?? T0;
        for (var i = 0; i < count; i++)
        {
            var open = price;
            var close = Math.Round(open * (decimal)(1 + (random.NextDouble() - 0.5) * 0.0016), 1);
            var high = Math.Max(open, close) + Math.Round((decimal)random.NextDouble() * 15m, 1);
            var low = Math.Min(open, close) - Math.Round((decimal)random.NextDouble() * 15m, 1);
            var volume = Math.Round((decimal)random.NextDouble() * 20m, 3);
            price = close;
            if (skip?.Invoke(i) != true)
            {
                candles.Add(new Candle(t0.AddMinutes(i), open, high, low, close, volume));
            }
        }

        return CandleSeries.Create(candles, TimeSpan.FromMinutes(1));
    }

    /// <summary>The candles opening before <paramref name="end"/>.</summary>
    public static CandleSeries Until(CandleSeries series, DateTime end)
    {
        var index = series.IndexOf(end);
        return series.Slice(0, index >= 0 ? index : ~index);
    }

    /// <summary>The candles opening at or after <paramref name="start"/>.</summary>
    public static CandleSeries From(CandleSeries series, DateTime start)
    {
        var index = series.IndexOf(start);
        var first = index >= 0 ? index : ~index;
        return series.Slice(first, series.Count - first);
    }
}
