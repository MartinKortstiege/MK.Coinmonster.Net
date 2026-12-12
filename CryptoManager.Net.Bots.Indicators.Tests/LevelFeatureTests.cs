using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Market;
using CryptoManager.Net.Indicators;

namespace CryptoManager.Net.Bots.Indicators.Tests;

/// <summary>DCA-20 (Y5): volume profile, POC, anchored VWAPs as features, and the level model.</summary>
public class LevelFeatureTests
{
    // ------------------------------------------------------------------ volume profile on hand-made candles

    /// <summary>1000–1200 with 200 volume (1 per bin) plus 1000–1040 with 40 (another 1 per bin): bins 0–39 hold 2.</summary>
    private static VolumeProfileResult? TwoCandles(double lastClose)
        => VolumeProfile.Compute([1200, 1040], [1000, 1000], [1100, lastClose], [200, 40], 0, 2);

    [Test]
    public void Poc_IsTheBinWithTheMostVolume_ATieGoesToTheBinNearerTheLastClose()
    {
        var profile = TwoCandles(1010.2)!;
        Assert.That(profile.Step, Is.EqualTo(1), "range / 200");
        Assert.That(profile.Volumes, Has.Length.EqualTo(200));
        Assert.That(profile.Volumes[..40], Is.All.EqualTo(2));
        Assert.That(profile.Volumes[40..], Is.All.EqualTo(1));
        Assert.That(profile.Poc, Is.EqualTo(1010.5), "bins 0–39 tie; 1010.2 lies in bin 10");
        Assert.That(TwoCandles(1035.9)!.Poc, Is.EqualTo(1035.5));
        Assert.That(TwoCandles(1190)!.Poc, Is.EqualTo(1039.5), "the tied bin nearest to a close above them");
    }

    [Test]
    public void ValueArea_GrowsFromThePocTowardsMoreVolume_UntilSeventyPercent()
    {
        // 240 total, 168 needed: bins 10–39 (60, upwards first on equal volume), then 0–9 (more volume below: 80),
        // then 88 bins of 1 above: 40–127.
        var profile = TwoCandles(1010.2)!;
        Assert.That(profile.ValueAreaLow, Is.EqualTo(1000));
        Assert.That(profile.ValueAreaHigh, Is.EqualTo(1128));
    }

    [Test]
    public void Profile_TickBoundsTheBins_AndAPriceWithoutRangeIsOneBin()
    {
        Assert.That(VolumeProfile.Compute([1200, 1040], [1000, 1000], [1100, 1010], [200, 40], 0, 2, tick: 5)!.Volumes, Has.Length.EqualTo(40));
        var flat = VolumeProfile.Compute([100, 100], [100, 100], [100, 100], [3, 4], 0, 2)!;
        Assert.That((flat.Poc, flat.ValueAreaLow, flat.ValueAreaHigh), Is.EqualTo((100.0, 100.0, 100.0)));
        Assert.That(VolumeProfile.Compute([100], [90], [95], [0], 0, 1), Is.Null, "no volume, no profile");
    }

    [Test]
    public void PocOfTheDay_IsTheProfileOfTheCompletedPreviousDay_FromItsEndOn()
    {
        var minutes = Minutes.RandomWalk(3 * 1440);
        var poc = FeatureDefinition.Parse("poc(day)@1m");
        var provider = new IndicatorMarketContextProvider(minutes, [poc]);
        double Expected(int day)
        {
            var (high, low, close, volume) = Columns(minutes);
            return VolumeProfile.Compute(high, low, close, volume, day * 1440, (day + 1) * 1440)!.Poc;
        }

        Assert.That(provider.AvailableFrom(poc), Is.EqualTo(Minutes.T0.AddDays(1)), "the first day ends at 00:00 of the second");
        Assert.That(provider.GetContext(Minutes.T0.AddDays(1).AddMinutes(-1))!.Features.ContainsKey(poc.Name), Is.False, "day 0 still running");
        foreach (var minute in new[] { 0, 1, 600, 1439 })
        {
            Assert.That(provider.GetContext(Minutes.T0.AddDays(1).AddMinutes(minute))!.Features[poc.Name], Is.EqualTo(Expected(0)), $"minute {minute} of day 1");
        }

        Assert.That(provider.GetContext(Minutes.T0.AddDays(2).AddMinutes(30))!.Features[poc.Name], Is.EqualTo(Expected(1)));
    }

    // ------------------------------------------------------------------ anchored VWAPs

    [Test]
    public void AthAnchoredVwap_StartsOverAtEveryNewHigh()
    {
        double[] high = [10, 12, 11, 15, 14, 13];
        double[] low = [9, 10, 10, 12, 12, 11];
        double[] close = [9.5, 11, 10.5, 14, 13, 12];
        double[] volume = [1, 2, 3, 4, 5, 6];
        var vwap = IndicatorMath.AllTimeHighAnchoredVwap(high, low, close, volume);

        double Typical(int i) => (high[i] + low[i] + close[i]) / 3;
        Assert.That(vwap[2], Is.EqualTo((Typical(1) * 2 + Typical(2) * 3) / 5).Within(1e-12), "anchored at the high of candle 1");
        Assert.That(vwap[3], Is.EqualTo(Typical(3)).Within(1e-12), "new high: anchored at candle 3");
        Assert.That(vwap[5], Is.EqualTo((Typical(3) * 4 + Typical(4) * 5 + Typical(5) * 6) / 15).Within(1e-12));
    }

    [Test]
    public void SwingAnchor_CountsOnlyFromItsConfirmation_NotLikeTheChart()
    {
        // High at candle 5 (105); 2 % below is 102.9 - candle 7 (103) doesn't confirm, candle 8 (101.5) does.
        double[] high = [100, 101, 102, 103, 104, 105, 104.5, 104, 103];
        double[] low = [99, 100, 101, 102, 103, 104, 104, 103, 101.5];
        var close = high.Zip(low, (h, l) => (h + l) / 2).ToArray();
        var volume = Enumerable.Repeat(1.0, high.Length).ToArray();

        var bot = IndicatorMath.ConfirmedSwingAnchoredVwap(high, low, close, volume, 2).FromLastSwingHigh;
        Assert.That(bot[..8], Is.All.Null, "not known before the confirming candle");
        var expected = Enumerable.Range(5, 4).Average(i => (high[i] + low[i] + close[i]) / 3);
        Assert.That(bot[8], Is.EqualTo(expected).Within(1e-12), "VWAP from the pivot (5) to now");
    }

    // ------------------------------------------------------------------ features: no look-ahead, determinism, names

    private static readonly FeatureDefinition[] LevelFeatures =
    [
        FeatureDefinition.Parse("poc(day)@1m"),
        FeatureDefinition.Parse("poc(week)@1h"),
        FeatureDefinition.Parse("avwap(ath)@1m"),
        FeatureDefinition.Parse("avwap(swinglow,1)@15m"),
        FeatureDefinition.Parse("avwap(swinghigh,1)@1h")
    ];

    [Test]
    public void NoLookAhead_LevelFeatures_AValueAtT_IgnoresEverythingAfterT()
    {
        var full = Minutes.RandomWalk(20 * 1440, seed: 5);
        var hours = TimeframeAggregator.Aggregate(full, FeatureTimeframe.H1);
        var provider = new IndicatorMarketContextProvider(full, LevelFeatures, hours: hours);
        var times = new[] { 13.0, 13.5, 14.0 + 7 / 1440.0, 15.25, 17.0 + 59 / 1440.0, 19.999 }
            .Select(d => Minutes.T0.AddMinutes(Math.Round(d * 1440)));

        foreach (var t in times)
        {
            var minutes = Minutes.Until(full, t);
            var truncated = new IndicatorMarketContextProvider(minutes, LevelFeatures, hours: Minutes.Until(hours, t));
            var expected = provider.GetContext(t)!.Features;
            Assert.That(expected.Keys, Is.EquivalentTo(LevelFeatures.Select(f => f.Name)), $"{t:o}: all available");
            Assert.That(truncated.GetContext(t)!.Features, Is.EqualTo(expected), $"{t:o}: candles after T changed a value");
            Assert.That(new IndicatorMarketContextProvider(minutes, LevelFeatures).GetContext(t)!.Features, Is.EqualTo(expected),
                $"{t:o}: hours aggregated from the minutes give the same");
        }
    }

    [Test]
    public void LevelFeatures_AreDeterministic_AndTheHoursArePartOfTheIdentity()
    {
        var minutes = Minutes.RandomWalk(10 * 1440);
        var hours = TimeframeAggregator.Aggregate(minutes, FeatureTimeframe.H1);
        var a = new IndicatorMarketContextProvider(minutes, LevelFeatures, hours: hours);
        var b = new IndicatorMarketContextProvider(minutes, LevelFeatures, parallel: true, hours: hours);
        var end = Minutes.T0.AddDays(10);

        Assert.That(b.Identity, Is.EqualTo(a.Identity));
        Assert.That(b.GetContext(end)!.Features, Is.EqualTo(a.GetContext(end)!.Features));
        var longerHours = TimeframeAggregator.Aggregate(Minutes.RandomWalk(20 * 1440, start: Minutes.T0.AddDays(-10)), FeatureTimeframe.H1);
        Assert.That(new IndicatorMarketContextProvider(minutes, LevelFeatures, hours: longerHours).Identity, Is.Not.EqualTo(a.Identity),
            "another 1h history (e.g. an earlier ATH) - another run key");
        Assert.That(new IndicatorMarketContextProvider(minutes, [FeatureDefinition.Parse("poc(day)@1m")], hours: longerHours).Identity,
            Is.EqualTo(new IndicatorMarketContextProvider(minutes, [FeatureDefinition.Parse("poc(day)@1m")]).Identity), "a POC doesn't read the hours");
    }

    [TestCase("poc(day)@1m")]
    [TestCase("poc(week)@4h")]
    [TestCase("avwap(ath)@1h")]
    [TestCase("avwap(swinglow,2)@15m")]
    [TestCase("avwap(swinghigh,5)@1m[1]")]
    public void Names_RoundTrip(string name) => Assert.That(FeatureDefinition.Parse(name).Name, Is.EqualTo(name));

    [TestCase("poc(month)@1m")]
    [TestCase("avwap(ath,2)@1m")]
    [TestCase("avwap(swinglow)@1m")]
    [TestCase("avwap(swinglow,0)@1m")]
    [TestCase("avwap(swinglow,51)@1m")]
    public void InvalidNames_AreRejected(string name) => Assert.That(() => FeatureDefinition.Parse(name), Throws.InstanceOf<FormatException>().Or.InstanceOf<ArgumentException>());

    [Test]
    public void Warmup_PocCoversThePreviousPeriod_AvwapNeedsTheHours()
    {
        Assert.That(FeatureDefinition.Parse("poc(day)@1m").NeedsHourlyHistory, Is.False);
        Assert.That(FeatureDefinition.Parse("avwap(ath)@1m").NeedsHourlyHistory, Is.True);
        Assert.That(FeatureDefinition.Parse("poc(week)@1m").Warmup, Is.GreaterThanOrEqualTo(TimeSpan.FromDays(14)), "a full previous week from any start");
    }

    // ------------------------------------------------------------------ level model

    [Test]
    public void Levels_OfTheChosenFamilies_AvailableOnly_SortedByPrice()
    {
        var context = new MarketContext(Minutes.T0, MarketPhase.Unknown, new Dictionary<string, double>
        {
            ["vwap(day)@1m"] = 101,
            ["vwap(week)@1m"] = 99,
            ["poc(day)@1m"] = 100.2,
            ["avwap(ath)@1m"] = 120,
            ["rsi(14)@1m"] = 55
        });

        var levels = LevelModel.From(context, [LevelFamily.VwapDay, LevelFamily.VwapWeek, LevelFamily.VwapMonth, LevelFamily.PocDay, LevelFamily.PocWeek]);
        Assert.That(levels.Select(l => l.Name), Is.EqualTo(new[] { "vwap(week)@1m", "poc(day)@1m", "vwap(day)@1m" }),
            "month VWAP and week POC not available, ATH family not chosen");
        Assert.That(levels[1].Family, Is.EqualTo(LevelFamily.PocDay));
        Assert.That(LevelModel.Features([LevelFamily.AvwapSwingLow, LevelFamily.AvwapSwingHigh], 3).Select(f => f.Name),
            Is.EqualTo(new[] { "avwap(swinglow,3)@1m", "avwap(swinghigh,3)@1m" }));
    }

    [Test]
    public void Cluster_MergesWithinClusterPctOfTheZonesFirstLevel_TheEdgeFacingThePriceCounts()
    {
        Level L(string name, double price) => new(LevelFamily.VwapDay, name, price);
        var zones = LevelModel.Cluster([L("e", 104), L("a", 100), L("b", 100.4), L("c", 100.9), L("d", 101.2)], clusterPct: 1);

        Assert.That(zones.Select(z => (z.Low, z.High)), Is.EqualTo(new[] { (100.0, 100.9), (101.2, 101.2), (104.0, 104.0) }),
            "101.2 is more than 1 % above 100 - no chaining");
        Assert.That(zones[0].Levels.Select(l => l.Name), Is.EqualTo(new[] { "a", "b", "c" }));
        Assert.That(zones[0].EdgeFacing(102), Is.EqualTo(100.9), "support below: its upper edge");
        Assert.That(zones[0].EdgeFacing(95), Is.EqualTo(100), "resistance above: its lower edge");
        Assert.That(zones[0].EdgeFacing(100.5), Is.EqualTo(100.5), "inside the zone");
        Assert.That(zones[0].EdgeLevel(95).Name, Is.EqualTo("a"));
        Assert.That(zones[0].EdgeLevel(102).Name, Is.EqualTo("c"));
        Assert.That(LevelModel.Cluster([L("a", 100), L("b", 100.4)], 0), Has.Count.EqualTo(2));
    }

    [Test]
    public void ArchivePath_OneHourCandles()
    {
        var file = new ArchiveFile(ArchiveFileKind.Month, new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.That(BinanceArchiveFormat.KlinePath("BTCUSDT", file, interval: ArchiveInterval.OneHour),
            Is.EqualTo("data/futures/um/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-2024-03.zip"));
        Assert.That(BinanceArchiveFormat.KlinePath("BTCUSDT", file), Is.EqualTo("data/futures/um/monthly/klines/BTCUSDT/1m/BTCUSDT-1m-2024-03.zip"));
    }

    private static (double[] High, double[] Low, double[] Close, double[] Volume) Columns(CandleSeries series)
    {
        var n = series.Count;
        var (high, low, close, volume) = (new double[n], new double[n], new double[n], new double[n]);
        for (var i = 0; i < n; i++)
        {
            high[i] = (double)series.High(i);
            low[i] = (double)series.Low(i);
            close[i] = (double)series.Close(i);
            volume[i] = (double)series.Volume(i);
        }

        return (high, low, close, volume);
    }
}
