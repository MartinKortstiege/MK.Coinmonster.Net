using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Indicators;

namespace CryptoManager.Net.Bots.Indicators.Tests;

public class IndicatorMarketContextProviderTests
{
    /// <summary>Features whose warm-up fits into 20 days of 1m data.</summary>
    private static readonly FeatureDefinition[] Features =
    [
        FeatureDefinition.Parse("close@1d"),
        FeatureDefinition.Parse("ema(20)@15m"),
        FeatureDefinition.Parse("dema(10)@1h"),
        FeatureDefinition.Parse("rsi(14)@1h"),
        FeatureDefinition.Parse("macd(12,26,9).hist@15m"),
        FeatureDefinition.Parse("vwap(day)@1m"),
        FeatureDefinition.Parse("vwap(week)@1h"),
        FeatureDefinition.Parse("wavetrend(10,21).wt2@5m")
    ];

    [Test]
    public void NoLookAhead_AValueAtT_IgnoresEverythingAfterT()
    {
        var full = Minutes.RandomWalk(20 * 1440);
        var provider = new IndicatorMarketContextProvider(full, Features);
        var times = new[] { 13.0, 13.5, 14.0 + 7 / 1440.0, 15.25, 17.0 + 59 / 1440.0, 19.999 }
            .Select(d => Minutes.T0.AddMinutes(Math.Round(d * 1440)));

        foreach (var t in times)
        {
            var truncated = new IndicatorMarketContextProvider(Minutes.Until(full, t), Features);
            var expected = provider.GetContext(t)!.Features;
            Assert.That(expected, Has.Count.EqualTo(Features.Length), $"{t:o}: all features available after their warm-up");
            Assert.That(truncated.GetContext(t)!.Features, Is.EqualTo(expected), $"{t:o}: candles after T changed a value");
        }
    }

    [Test]
    public void AnHourlyValue_ChangesOnlyAtFullHours_FromTheHourThatJustEnded()
    {
        var full = Minutes.RandomWalk(15 * 1440);
        var rsi = FeatureDefinition.Parse("rsi(14)@1h");
        var provider = new IndicatorMarketContextProvider(full, [rsi]);
        var hourly = IndicatorMath.Rsi(Enumerable.Range(0, 15 * 24).Select(h => (double)full.Close(h * 60 + 59)).ToArray(), 14);

        double? previous = null;
        var changes = 0;
        for (var i = 13 * 1440; i < full.Count; i++)
        {
            var close = full.OpenTime(i).AddMinutes(1);
            var value = provider.GetContext(close)!.Features[rsi.Name];
            if (previous != null && value != previous)
            {
                changes++;
                Assert.That(close.Minute, Is.EqualTo(0), $"changed at {close:o}");
            }

            if (close.Minute == 0)
            {
                // The value at hh:00 is the RSI of the hour [hh-1:00, hh:00) - and stays until hh+1:00.
                Assert.That(value, Is.EqualTo(hourly[(int)(close - Minutes.T0).TotalHours - 1]));
            }

            previous = value;
        }

        Assert.That(changes, Is.GreaterThan(40));
    }

    /// <summary>
    /// Parity backtest ↔ live (E1): a live bot computes over a window of the latest candles, the backtest over the whole
    /// series. With the definition's warm-up as the window both give the same value (relative deviation &lt; 1e-6 of the
    /// value's scale: the price for price-like values, 100 for RSI and WaveTrend).
    /// </summary>
    [TestCase("ema(9)@1m")]
    [TestCase("ema(200)@1m")]
    [TestCase("ema(50)@5m")]
    [TestCase("dema(20)@1m")]
    [TestCase("dema(50)@1m")]
    [TestCase("rsi(14)@1m")]
    [TestCase("rsi(100)@1m")]
    [TestCase("rsi(14)@15m")]
    [TestCase("macd(12,26,9).line@1m")]
    [TestCase("macd(12,26,9).signal@1m")]
    [TestCase("macd(12,26,9).hist@5m")]
    [TestCase("wavetrend(10,21).wt1@1m")]
    [TestCase("wavetrend(10,21).wt2@5m")]
    [TestCase("vwap(day)@15m")]
    [TestCase("close@1h")]
    public void AWindowOfTheWarmup_GivesTheValueOfTheLongSeries(string name)
    {
        var definition = FeatureDefinition.Parse(name);
        var warmupMinutes = (int)definition.Warmup.TotalMinutes;
        var full = Minutes.RandomWalk(Math.Max(4 * warmupMinutes, 3 * 1440), seed: 7);
        var end = full.LastOpenTime!.Value.AddMinutes(1);
        var expected = new IndicatorMarketContextProvider(full, [definition]).GetContext(end)!.Features[name];
        var scale = definition.Kind is FeatureKind.Rsi or FeatureKind.WaveTrend ? 100 : (double)full.Close(full.Count - 1);

        // Aligned to the interval, and - above 1m - one minute before the next interval starts (the window's first
        // candle of the interval has a single minute; the warm-up's extra interval covers it).
        var interval = (int)definition.Timeframe.Duration().TotalMinutes;
        foreach (var offset in interval > 1 ? new[] { 0, interval - 1 } : [0])
        {
            var window = Minutes.From(full, end - definition.Warmup + TimeSpan.FromMinutes(offset));
            var features = new IndicatorMarketContextProvider(window, [definition]).GetContext(end)!.Features;
            Assert.That(features.ContainsKey(name), Is.True, $"offset {offset}: available after the warm-up");
            Assert.That(Math.Abs(features[name] - expected), Is.LessThanOrEqualTo(1e-6 * Math.Max(Math.Abs(expected), scale)),
                $"offset {offset}: window {features[name]:R} vs. long series {expected:R}");
        }
    }

    [Test]
    public void Warmup_ValuesAreNotAvailableBefore()
    {
        var full = Minutes.RandomWalk(16 * 1440, start: Minutes.T0.AddHours(6));
        var rsi = FeatureDefinition.Parse("rsi(14)@1h");
        var vwap = FeatureDefinition.Parse("vwap(day)@1m");
        var provider = new IndicatorMarketContextProvider(full, [rsi, vwap]);

        // 280 hourly candles: the first starts at 06:00, the 280th ends 280 h later.
        var rsiFrom = Minutes.T0.AddHours(6 + 280);
        Assert.That(provider.AvailableFrom(rsi), Is.EqualTo(rsiFrom));
        Assert.That(provider.GetContext(rsiFrom.AddMinutes(-1))!.Features.ContainsKey(rsi.Name), Is.False);
        Assert.That(provider.GetContext(rsiFrom)!.Features.ContainsKey(rsi.Name), Is.True);
        // The day the data starts in is not covered from 00:00 - the VWAP counts from the next day.
        Assert.That(provider.AvailableFrom(vwap), Is.EqualTo(Minutes.T0.AddDays(1).AddMinutes(1)));
        Assert.That(new IndicatorMarketContextProvider(Minutes.RandomWalk(1440), [vwap]).AvailableFrom(vwap), Is.EqualTo(Minutes.T0.AddMinutes(1)),
            "data from 00:00 covers its day");
        Assert.That(new IndicatorMarketContextProvider(Minutes.RandomWalk(1440), [rsi]).AvailableFrom(rsi), Is.Null, "a day of data never warms up 280 hours");
    }

    /// <summary>What the backtest service does (I1 point 4): load from <see cref="FeatureDefinition.HistoryStart"/>,
    /// compute over everything, simulate from the period's start.</summary>
    [Test]
    public void TheHistoryBeforeThePeriod_MakesEveryFeatureAvailableFromTheFirstClose()
    {
        var features = new[] { FeatureDefinition.Parse("rsi(14)@1h"), FeatureDefinition.Parse("vwap(week)@15m"), FeatureDefinition.Parse("ema(20)@4h") };
        var periodStart = Minutes.T0.AddDays(20).AddHours(9).AddMinutes(30);
        var historyStart = FeatureDefinition.HistoryStart(features, periodStart);
        Assert.That(historyStart, Is.EqualTo(new DateTime(2025, 12, 12, 0, 0, 0, DateTimeKind.Utc)),
            "ema(20)@4h: 241 × 4h = 40 days 4 h before 21.01. 09:30, rounded down to the day");

        var data = Minutes.RandomWalk(60 * 1440, start: Minutes.T0.AddDays(-25));
        var history = Minutes.From(data, historyStart);
        var period = Minutes.From(history, periodStart);
        var provider = new IndicatorMarketContextProvider(history, features);

        Assert.That(provider.AvailabilityNotices(periodStart, period.LastOpenTime!.Value.AddMinutes(1)), Is.Empty);
        Assert.That(provider.GetContext(periodStart.AddMinutes(1))!.Features.Keys, Is.EquivalentTo(features.Select(f => f.Name)));

        // Data only from 3 days before the start (e.g. a listing): rsi(14)@1h needs 280 h and comes ~8.7 days into the
        // period, ema(20)@4h (40 days) never within it - both with a notice; the weekly VWAP covers its week.
        var shortHistory = new IndicatorMarketContextProvider(Minutes.From(history, periodStart.AddDays(-3)), features);
        var notices = shortHistory.AvailabilityNotices(periodStart, Minutes.T0.AddDays(35));
        Assert.That(notices, Has.Count.EqualTo(2));
        Assert.That(notices[0], Does.StartWith("Indikator ema(20)@4h: zu wenig Historie – im ganzen Zeitraum"));
        Assert.That(notices[1], Is.EqualTo($"Indikator rsi(14)@1h: zu wenig Historie vor dem Start – erst ab " +
                                           $"{shortHistory.AvailableFrom(features[0]):dd.MM.yyyy HH:mm} UTC verfügbar, vorher „nicht verfügbar“."));
    }

    [Test]
    public void Gaps_TheLastValueBeforeStays_AndTheSeriesGoesOn()
    {
        // Three hours missing on day 14.
        var gapStart = 14 * 1440 + 600;
        var full = Minutes.RandomWalk(16 * 1440, skip: i => i >= gapStart && i < gapStart + 180);
        var rsi = FeatureDefinition.Parse("rsi(14)@1h");
        var provider = new IndicatorMarketContextProvider(full, [rsi]);
        var beforeGap = Minutes.T0.AddMinutes(gapStart);

        var last = provider.GetContext(beforeGap)!.Features[rsi.Name];
        Assert.That(provider.GetContext(beforeGap.AddHours(2))!.Features[rsi.Name], Is.EqualTo(last), "nothing new is known inside the gap");
        Assert.That(provider.GetContext(beforeGap.AddHours(4))!.Features[rsi.Name], Is.Not.EqualTo(last), "the first hour after the gap");
        Assert.That(new IndicatorMarketContextProvider(full, [rsi]).GetContext(beforeGap.AddHours(10))!.Features,
            Is.EqualTo(provider.GetContext(beforeGap.AddHours(10))!.Features), "deterministic");
    }

    [Test]
    public void Identity_NamesVersionFeaturesAndData()
    {
        var data = Minutes.RandomWalk(2 * 1440);
        var a = new IndicatorMarketContextProvider(data, [FeatureDefinition.Parse("rsi(14)@1m"), FeatureDefinition.Parse("ema(9)@5m")]);
        var b = new IndicatorMarketContextProvider(data, [FeatureDefinition.Parse("ema(9)@5m"), FeatureDefinition.Parse("rsi(14)@1m"), FeatureDefinition.Parse("ema(9)@5m")]);

        Assert.That(a.Identity, Is.EqualTo(b.Identity), "order and duplicates don't matter");
        Assert.That(a.Identity, Does.StartWith($"indicators-v{IndicatorFeatures.Version};ema(9)@5m,rsi(14)@1m;"));
        Assert.That(new IndicatorMarketContextProvider(data, [FeatureDefinition.Parse("rsi(14)@1m")]).Identity, Is.Not.EqualTo(a.Identity));
        Assert.That(new IndicatorMarketContextProvider(Minutes.RandomWalk(2 * 1440, seed: 2), a.Definitions).Identity, Is.Not.EqualTo(a.Identity),
            "other history, other values");
    }
}

public class RunKeyWithFeaturesTests
{
    private static readonly BacktestSettings Settings = new() { FundingMode = FundingMode.Off };

    [Test]
    public void WithoutFeatures_TheKeyIsTheOldOne()
    {
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT");
        var rules = Rules();
        var candles = Minutes.RandomWalk(1440);
        var result = BacktestRunner.Run(config, candles, null, rules, Settings);

        // The formula before I1, written out: five lines, SHA-256.
        var old = string.Join('\n', result.Info.EngineVersion, DcaConfigSchema.ComputeHash(config), result.Info.DataFingerprint,
            JsonSerializer.Serialize(result.Info.Settings, DcaConfigSchema.SerializerOptions), JsonSerializer.Serialize(result.Info.Rules, DcaConfigSchema.SerializerOptions));
        Assert.That(result.Info.MarketContextIdentity, Is.Null);
        Assert.That(BacktestRunKey.Of(result), Is.EqualTo(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(old)))));
        Assert.That(BacktestResultSerializer.Serialize(result), Does.Not.Contain("marketContextIdentity"), "stored results unchanged");
    }

    [Test]
    public void WithFeatures_TheProvidersIdentityIsPartOfTheKey()
    {
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT");
        var history = Minutes.RandomWalk(3 * 1440);
        var period = Minutes.From(history, Minutes.T0.AddDays(1));
        var provider = new IndicatorMarketContextProvider(history, [FeatureDefinition.Parse("rsi(14)@1m")]);

        var plain = BacktestRunner.Run(config, period, null, Rules(), Settings);
        var withFeatures = BacktestRunner.Run(config, period, null, Rules(), Settings, provider);
        var again = BacktestRunner.Run(config, period, null, Rules(), Settings, new IndicatorMarketContextProvider(history, provider.Definitions));

        Assert.That(withFeatures.Info.MarketContextIdentity, Is.EqualTo(provider.Identity));
        Assert.That(BacktestRunKey.Of(withFeatures), Is.Not.EqualTo(BacktestRunKey.Of(plain)));
        Assert.That(BacktestRunKey.Of(again), Is.EqualTo(BacktestRunKey.Of(withFeatures)));
        Assert.That(BacktestRunKey.Of(withFeatures), Is.EqualTo(BacktestRunKey.Compute(withFeatures.Info.EngineVersion, DcaConfigSchema.ComputeHash(config),
            withFeatures.Info.DataFingerprint, Settings, withFeatures.Info.Rules, provider.Identity)), "a host can compute it before the run");
        // Features nobody reads don't change what the bot does.
        Assert.That(BacktestResultSerializer.SerializeMetrics(withFeatures.Metrics), Is.EqualTo(BacktestResultSerializer.SerializeMetrics(plain.Metrics)));
    }

    private static SymbolTradingRules Rules() => new(TickSize: 0.1m, QtyStep: 0.001m, MinQty: 0.001m, MinNotional: 5m, MaxLeverage: 100m,
        MaintenanceMarginRate: 0.005m, MakerFeeRate: 0.0002m, TakerFeeRate: 0.00055m);
}

public class WaveTrendTests
{
    /// <summary>LazyBear's formula written out step by step, against <see cref="IndicatorMath.WaveTrend"/>.</summary>
    [Test]
    public void FollowsTheOpenFormula()
    {
        var minutes = Minutes.RandomWalk(400, seed: 3);
        var high = Enumerable.Range(0, minutes.Count).Select(i => (double)minutes.High(i)).ToArray();
        var low = Enumerable.Range(0, minutes.Count).Select(i => (double)minutes.Low(i)).ToArray();
        var close = Enumerable.Range(0, minutes.Count).Select(i => (double)minutes.Close(i)).ToArray();
        var (wt1, wt2) = IndicatorMath.WaveTrend(high, low, close);

        var ap = Enumerable.Range(0, close.Length).Select(i => (double?)((high[i] + low[i] + close[i]) / 3)).ToArray();
        var esa = IndicatorMath.Ema(ap, 10);
        var d = IndicatorMath.Ema(ap.Select((a, i) => esa[i] is { } e ? Math.Abs(a!.Value - e) : (double?)null).ToArray(), 10);
        var ci = ap.Select((a, i) => esa[i] is { } e && d[i] is { } dev ? (a!.Value - e) / (0.015 * dev) : (double?)null).ToArray();
        var expected1 = IndicatorMath.Ema(ci, 21);

        Assert.That(wt1, Is.EqualTo(expected1));
        var first = Array.FindIndex(expected1, v => v.HasValue);
        Assert.That(first, Is.EqualTo(9 + 9 + 20), "three EMAs seed one after another");
        Assert.That(wt2[first + 3], Is.EqualTo((expected1[first]! + expected1[first + 1]! + expected1[first + 2]! + expected1[first + 3]!) / 4).Within(1e-12));
        Assert.That(wt2[first + 2], Is.Null, "the 4-candle average needs four values");
    }
}
