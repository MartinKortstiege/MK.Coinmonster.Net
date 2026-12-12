using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Tests;

public class CoverageCalculatorTests
{
    private static readonly DateTime T0 = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);

    private static TimeRange R(int fromMinute, int toMinute) => new(T0.AddMinutes(fromMinute), T0.AddMinutes(toMinute));

    [Test]
    public void Merge_JoinsOverlappingAndTouchingRanges_AndDropsEmptyOnes()
    {
        var merged = CoverageCalculator.Merge([R(50, 60), R(0, 10), R(10, 20), R(15, 30), R(40, 40)]);

        Assert.That(merged, Is.EqualTo(new[] { R(0, 30), R(50, 60) }));
    }

    [Test]
    public void Missing_ReturnsTheUncoveredParts()
    {
        Assert.That(CoverageCalculator.Missing(R(0, 100), []), Is.EqualTo(new[] { R(0, 100) }), "nothing covered");
        Assert.That(CoverageCalculator.Missing(R(0, 100), [R(0, 100)]), Is.Empty, "fully covered");
        Assert.That(CoverageCalculator.Missing(R(0, 100), [R(-50, 500)]), Is.Empty, "covered by a larger range");
        Assert.That(CoverageCalculator.Missing(R(0, 100), [R(20, 30), R(60, 70)]), Is.EqualTo(new[] { R(0, 20), R(30, 60), R(70, 100) }));
        Assert.That(CoverageCalculator.Missing(R(0, 100), [R(-10, 40), R(90, 200)]), Is.EqualTo(new[] { R(40, 90) }));
        Assert.That(CoverageCalculator.Missing(R(0, 100), [R(200, 300)]), Is.EqualTo(new[] { R(0, 100) }), "coverage outside the request");
        Assert.That(CoverageCalculator.Missing(R(50, 50), []), Is.Empty, "empty request");
    }

    [Test]
    public void SplitIntoWindows_StaysOneStepBelowThePageLimit_AndTilesTheRangeExactly()
    {
        // 30 days of 1m candles with Bybit's 1000-candle pages -> windows of 999 minutes.
        var range = new TimeRange(T0, T0.AddDays(30));
        var windows = CoverageCalculator.SplitIntoWindows(range, TimeSpan.FromMinutes(1), 1000);

        Assert.That(windows, Has.Count.EqualTo(44), "43 200 minutes / 999 = 43.24");
        Assert.That(windows.All(w => w.Duration <= TimeSpan.FromMinutes(999)), Is.True);
        Assert.That(windows[0].From, Is.EqualTo(range.From));
        Assert.That(windows[^1].To, Is.EqualTo(range.To));
        for (var i = 1; i < windows.Count; i++)
        {
            Assert.That(windows[i].From, Is.EqualTo(windows[i - 1].To), "no gap, no overlap");
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => CoverageCalculator.SplitIntoWindows(range, TimeSpan.FromMinutes(1), 1));
    }

    [Test]
    public void Floor_AlignsToTheStep()
    {
        Assert.That(CoverageCalculator.Floor(T0.AddSeconds(59), TimeSpan.FromMinutes(1)), Is.EqualTo(T0));
        Assert.That(CoverageCalculator.Floor(T0.AddHours(13).AddMinutes(7), TimeSpan.FromDays(1)), Is.EqualTo(T0));
        Assert.That(CoverageCalculator.Floor(T0.AddMinutes(7), TimeSpan.FromMinutes(5)), Is.EqualTo(T0.AddMinutes(5)));
        Assert.That(CoverageCalculator.Floor(T0, TimeSpan.FromMinutes(1)).Kind, Is.EqualTo(DateTimeKind.Utc));
    }
}

public class CandleSeriesTests
{
    private static readonly DateTime T0 = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);

    private static Candle C(int minute, decimal close) => new(T0.AddMinutes(minute), close, close + 1, close - 1, close, 10m);

    [Test]
    public void Create_KeepsTheCandles_AndGivesIndexedAccess()
    {
        var series = CandleSeries.Create([C(0, 100m), C(1, 101m), C(2, 102m)], TimeSpan.FromMinutes(1));

        Assert.That(series.Count, Is.EqualTo(3));
        Assert.That(series[1], Is.EqualTo(C(1, 101m)));
        Assert.That(series.Close(2), Is.EqualTo(102m));
        Assert.That(series.High(0), Is.EqualTo(101m));
        Assert.That(series.OpenTime(2), Is.EqualTo(T0.AddMinutes(2)));
        Assert.That(series.OpenTimeUnix(0), Is.EqualTo(new DateTimeOffset(T0).ToUnixTimeSeconds()));
        Assert.That(series.FirstOpenTime, Is.EqualTo(T0));
        Assert.That(series.LastOpenTime, Is.EqualTo(T0.AddMinutes(2)));
        Assert.That(series.Gaps, Is.Empty);
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = series[3]);
    }

    [Test]
    public void Create_RejectsUnsortedDuplicateOrMisalignedCandles()
    {
        var minute = TimeSpan.FromMinutes(1);
        Assert.Throws<ArgumentException>(() => CandleSeries.Create([C(1, 1m), C(0, 1m)], minute), "descending");
        Assert.Throws<ArgumentException>(() => CandleSeries.Create([C(0, 1m), C(0, 2m)], minute), "duplicate");
        Assert.Throws<ArgumentException>(() => CandleSeries.Create([new Candle(T0.AddSeconds(30), 1m, 1m, 1m, 1m, 1m)], minute), "not aligned");
    }

    [Test]
    public void Gaps_AreReported_NotHidden()
    {
        var series = CandleSeries.Create([C(0, 1m), C(1, 1m), C(5, 1m), C(6, 1m), C(8, 1m)], TimeSpan.FromMinutes(1));

        Assert.That(series.Gaps, Is.EqualTo(new[]
        {
            new CandleGap(T0.AddMinutes(2), T0.AddMinutes(5), 3),
            new CandleGap(T0.AddMinutes(7), T0.AddMinutes(8), 1)
        }));
    }

    [Test]
    public void Slice_SharesTheData_AndIndexOfFindsCandles()
    {
        var series = CandleSeries.Create(Enumerable.Range(0, 10).Select(i => C(i, 100m + i)).ToList(), TimeSpan.FromMinutes(1));
        var slice = series.Slice(3, 4);

        Assert.That(slice.Count, Is.EqualTo(4));
        Assert.That(slice.Close(0), Is.EqualTo(103m));
        Assert.That(slice.LastOpenTime, Is.EqualTo(T0.AddMinutes(6)));
        Assert.That(slice.IndexOf(T0.AddMinutes(5)), Is.EqualTo(2));
        Assert.That(~slice.IndexOf(T0.AddMinutes(20)), Is.EqualTo(4), "insertion point after the slice");
        Assert.That(series.IndexOf(T0.AddMinutes(9)), Is.EqualTo(9));
        Assert.Throws<ArgumentOutOfRangeException>(() => series.Slice(8, 3));
    }

    [Test]
    public void Series_CanBeReadConcurrently()
    {
        var series = CandleSeries.Create(Enumerable.Range(0, 50_000).Select(i => C(i, i)).ToList(), TimeSpan.FromMinutes(1));
        var sums = new decimal[8];
        Parallel.For(0, sums.Length, t =>
        {
            for (var i = 0; i < series.Count; i++)
            {
                sums[t] += series.Close(i);
            }
        });

        Assert.That(sums.Distinct().Single(), Is.EqualTo(Enumerable.Range(0, 50_000).Sum(i => (decimal)i)));
    }
}

public class PerpSymbolResolverTests
{
    private static PerpSymbolInfo Perp(string exchange, string symbol, string baseAsset)
        => new(exchange, symbol, baseAsset, "USDT", TestData.BtcRules(), null, []);

    [Test]
    public void WatchlistId_MapsToTheExchangesPerpetualByBaseAndQuote()
    {
        var okx = new[] { Perp("OKX", "ETH-USDT-SWAP", "ETH"), Perp("OKX", "BTC-USDT-SWAP", "BTC") };

        Assert.That(PerpSymbolResolver.Resolve("OKX-BTC-USDT", okx).Symbol, Is.EqualTo("BTC-USDT-SWAP"));
        Assert.That(PerpSymbolResolver.Resolve("OKX-btc-usdt", okx).Symbol, Is.EqualTo("BTC-USDT-SWAP"), "case-insensitive");
        Assert.That(PerpSymbolResolver.ParseWatchlistId("Bybit-BTC-USDT"), Is.EqualTo(("Bybit", "BTC", "USDT")));
    }

    [Test]
    public void UnknownOrPrefixedContracts_AreNotGuessed()
    {
        var bybit = new[] { Perp("Bybit", "1000PEPEUSDT", "1000PEPE") };

        var ex = Assert.Throws<MarketDataException>(() => PerpSymbolResolver.Resolve("Bybit-PEPE-USDT", bybit));
        Assert.That(ex!.Message, Is.EqualTo("PEPE/USDT ist auf Bybit nicht als Perpetual verfügbar."));
        Assert.Throws<FormatException>(() => PerpSymbolResolver.ParseWatchlistId("BTCUSDT"));
    }
}
