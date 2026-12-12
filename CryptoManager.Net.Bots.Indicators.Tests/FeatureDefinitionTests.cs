using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Indicators;

namespace CryptoManager.Net.Bots.Indicators.Tests;

public class FeatureDefinitionTests
{
    [TestCase("close@1d")]
    [TestCase("ema(50)@4h")]
    [TestCase("dema(20)@15m")]
    [TestCase("rsi(14)@1h")]
    [TestCase("macd(12,26,9).line@1m")]
    [TestCase("macd(12,26,9).signal@5m")]
    [TestCase("macd(12,26,9).hist@4h")]
    [TestCase("vwap(day)@1m")]
    [TestCase("vwap(week)@1h")]
    [TestCase("vwap(month)@15m")]
    [TestCase("wavetrend(10,21).wt1@15m")]
    [TestCase("wavetrend(10,21).wt2@1h")]
    public void TheName_IsStable_AndParsesBack(string name)
    {
        var definition = FeatureDefinition.Parse(name);

        Assert.That(definition.Name, Is.EqualTo(name));
        Assert.That(definition.ToString(), Is.EqualTo(name));
        Assert.That(FeatureDefinition.Parse(definition.Name), Is.EqualTo(definition));
    }

    [TestCase("")]
    [TestCase("rsi(14)")]
    [TestCase("rsi(14)@2h")]
    [TestCase("rsi@1h")]
    [TestCase("rsi(1)@1h")]
    [TestCase("rsi(501)@1h")]
    [TestCase("macd(26,12,9).hist@1h")]
    [TestCase("macd(12,26,9)@1h")]
    [TestCase("macd(12,26,9).wt1@1h")]
    [TestCase("vwap(year)@1h")]
    [TestCase("wellenanker(10)@1h")]
    [TestCase("RSI(14)@1h")]
    [TestCase("rsi(14) @1h")]
    public void InvalidNames_AreRejected_WithAGermanMessage(string name)
    {
        Assert.That(FeatureDefinition.TryParse(name, out _), Is.False);
        Assert.That(() => FeatureDefinition.Parse(name), Throws.InstanceOf<FormatException>());
    }

    [Test]
    public void Factories_GiveTheSameNames()
    {
        Assert.That(FeatureDefinition.Rsi(14, FeatureTimeframe.H1).Name, Is.EqualTo("rsi(14)@1h"));
        Assert.That(FeatureDefinition.Macd(12, 26, 9, MacdOutput.Histogram, FeatureTimeframe.H4).Name, Is.EqualTo("macd(12,26,9).hist@4h"));
        Assert.That(FeatureDefinition.Vwap(VwapPeriod.Week, FeatureTimeframe.M15).Name, Is.EqualTo("vwap(week)@15m"));
        Assert.That(FeatureDefinition.WaveTrend(10, 21, WaveTrendOutput.Wt2, FeatureTimeframe.M5).Name, Is.EqualTo("wavetrend(10,21).wt2@5m"));
        Assert.That(FeatureDefinition.Close(FeatureTimeframe.D1).Name, Is.EqualTo("close@1d"));
    }

    [Test]
    public void Warmup_PerIndicator()
    {
        Assert.That(FeatureDefinition.Parse("ema(20)@1h").WarmupCandles, Is.EqualTo(240));
        Assert.That(FeatureDefinition.Parse("rsi(14)@1h").WarmupCandles, Is.EqualTo(280));
        Assert.That(FeatureDefinition.Parse("rsi(14)@1h").Warmup, Is.EqualTo(TimeSpan.FromHours(281)), "plus one interval for a cut-off first candle");
        Assert.That(FeatureDefinition.Parse("macd(12,26,9).hist@1h").WarmupCandles, Is.EqualTo(420));
        Assert.That(FeatureDefinition.Parse("vwap(week)@1h").Warmup, Is.EqualTo(TimeSpan.FromDays(7) + TimeSpan.FromHours(1)));
        Assert.That(FeatureDefinition.MaxWarmup([FeatureDefinition.Parse("rsi(14)@1m"), FeatureDefinition.Parse("ema(9)@1d")]), Is.EqualTo(TimeSpan.FromDays(109)));
        Assert.That(FeatureDefinition.MaxWarmup([]), Is.EqualTo(TimeSpan.Zero));
    }
}

public class TimeframeAggregatorTests
{
    [Test]
    public void Buckets_AreAlignedToUtc_WithOhlcv()
    {
        // 2026-01-01 03:30 to 05:29: a partial 03:00 hour, the hours 04:00 and 05:00 (partial too).
        var minutes = Minutes.RandomWalk(120, start: Minutes.T0.AddHours(3.5));
        var hours = TimeframeAggregator.Aggregate(minutes, FeatureTimeframe.H1);

        Assert.That(hours.Interval, Is.EqualTo(TimeSpan.FromHours(1)));
        Assert.That(Enumerable.Range(0, hours.Count).Select(hours.OpenTime), Is.EqualTo(new[] { Minutes.T0.AddHours(3), Minutes.T0.AddHours(4), Minutes.T0.AddHours(5) }));
        var hour4 = Minutes.From(Minutes.Until(minutes, Minutes.T0.AddHours(5)), Minutes.T0.AddHours(4));
        Assert.That(hour4.Count, Is.EqualTo(60));
        Assert.That(hours[1], Is.EqualTo(new Candle(Minutes.T0.AddHours(4), hour4.Open(0), Enumerable.Range(0, 60).Max(hour4.High),
            Enumerable.Range(0, 60).Min(hour4.Low), hour4.Close(59), Enumerable.Range(0, 60).Sum(hour4.Volume))));
        Assert.That(hours.Open(0), Is.EqualTo(minutes.Open(0)), "the cut-off first hour starts with the first minute");

        var fourHours = TimeframeAggregator.Aggregate(Minutes.RandomWalk(3 * 1440, start: Minutes.T0.AddHours(1)), FeatureTimeframe.H4);
        Assert.That(fourHours.OpenTime(0), Is.EqualTo(Minutes.T0), "4h buckets at 00/04/08/... UTC");
        Assert.That(fourHours.OpenTime(1), Is.EqualTo(Minutes.T0.AddHours(4)));
        var days = TimeframeAggregator.Aggregate(Minutes.RandomWalk(3 * 1440, start: Minutes.T0.AddHours(13)), FeatureTimeframe.D1);
        Assert.That(Enumerable.Range(0, days.Count).Select(days.OpenTime), Is.EqualTo(new[] { Minutes.T0, Minutes.T0.AddDays(1), Minutes.T0.AddDays(2), Minutes.T0.AddDays(3) }));
    }

    [Test]
    public void AMissingHour_HasNoBucket_AndOnlyMinutes_AreAccepted()
    {
        var minutes = Minutes.RandomWalk(6 * 60, skip: i => i is >= 120 and < 180);
        var hours = TimeframeAggregator.Aggregate(minutes, FeatureTimeframe.H1);

        Assert.That(hours.Count, Is.EqualTo(5));
        Assert.That(hours.Gaps.Single().From, Is.EqualTo(Minutes.T0.AddHours(2)));
        Assert.That(TimeframeAggregator.Aggregate(minutes, FeatureTimeframe.M1), Is.SameAs(minutes));
        Assert.That(() => TimeframeAggregator.Aggregate(hours, FeatureTimeframe.H4), Throws.ArgumentException);
    }
}
