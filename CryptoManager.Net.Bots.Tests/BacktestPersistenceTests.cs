using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>P7: what the app needs to store, recognize and redraw backtest runs.</summary>
public class BacktestPersistenceTests
{
    private static readonly BacktestSettings NoFunding = new() { FundingMode = FundingMode.Off };

    private static BacktestResult RunSynthetic(BacktestSettings? settings = null, IReadOnlyList<FundingPoint>? funding = null)
        => BacktestRunner.Run(TestData.Tv1(), BacktestData.Synthetic(days: 3), funding, TestData.BtcRules(), settings ?? NoFunding);

    // ---------------------------------------------------------------- serializer

    [Test]
    public void Gzip_RoundTripsTheWholeResult()
    {
        var result = RunSynthetic();
        Assert.That(result.Cycles, Is.Not.Empty, "the synthetic wave must produce cycles for this test to mean something");

        var restored = BacktestResultSerializer.FromGzip(BacktestResultSerializer.ToGzip(result));

        Assert.That(BacktestResultSerializer.Serialize(restored), Is.EqualTo(BacktestResultSerializer.Serialize(result)));
        Assert.That(restored.Fills.Select(f => f.OrderRef), Is.EqualTo(result.Fills.Select(f => f.OrderRef)));
        Assert.That(restored.Metrics, Is.EqualTo(result.Metrics).Using<BacktestMetrics>((a, b) =>
            BacktestResultSerializer.SerializeMetrics(a) == BacktestResultSerializer.SerializeMetrics(b)));
    }

    [Test]
    public void Gzip_IsMuchSmallerThanTheJson()
    {
        var result = RunSynthetic();

        var json = BacktestResultSerializer.Serialize(result);
        var gzip = BacktestResultSerializer.ToGzip(result);

        Assert.That(gzip.Length, Is.LessThan(json.Length / 3));
    }

    [Test]
    public void MetricsAndSettings_RoundTripOnTheirOwn()
    {
        var result = RunSynthetic();
        var settings = new BacktestSettings { SlippageBps = 3m, IntrabarModel = IntrabarModel.Pessimistic, AccountEquity = 500m };

        var metrics = BacktestResultSerializer.DeserializeMetrics(BacktestResultSerializer.SerializeMetrics(result.Metrics));
        var restoredSettings = BacktestResultSerializer.DeserializeSettings(BacktestResultSerializer.SerializeSettings(settings));

        Assert.That(metrics.NetProfit, Is.EqualTo(result.Metrics.NetProfit));
        Assert.That(metrics.AverageCycleDuration, Is.EqualTo(result.Metrics.AverageCycleDuration));
        Assert.That(metrics.AveragingDepthHistogram, Is.EqualTo(result.Metrics.AveragingDepthHistogram));
        Assert.That(restoredSettings, Is.EqualTo(settings));
    }

    // ---------------------------------------------------------------- run key & fingerprint

    [Test]
    public void Fingerprint_MatchesWhatTheRunReports()
    {
        var candles = BacktestData.Synthetic(days: 1);
        IReadOnlyList<FundingPoint> funding = [new(BacktestData.T0.AddHours(8), 0.0001m)];
        var historical = new BacktestSettings { FundingMode = FundingMode.Historical };

        foreach (var (settings, data) in new[] { (NoFunding, funding), (historical, funding), (historical, (IReadOnlyList<FundingPoint>)[]) })
        {
            var result = BacktestRunner.Run(TestData.Tv1(), candles, data, TestData.BtcRules(), settings);
            Assert.That(BacktestRunner.Fingerprint(candles, data, settings), Is.EqualTo(result.Info.DataFingerprint),
                $"{settings.FundingMode} with {data.Count} funding points");
        }
    }

    [Test]
    public void RunKey_IsStableForTheSameInputs_AndMatchesTheResult()
    {
        var first = RunSynthetic();
        var second = RunSynthetic();

        Assert.That(BacktestRunKey.Of(first), Is.EqualTo(BacktestRunKey.Of(second)));
        Assert.That(BacktestRunKey.Of(first), Is.EqualTo(BacktestRunKey.Compute(DcaEngine.EngineVersion, DcaConfigSchema.ComputeHash(TestData.Tv1()),
            first.Info.DataFingerprint, NoFunding, TestData.BtcRules())));
    }

    [Test]
    public void RunKey_BeforeTheRun_UsesTheEffectiveRules()
    {
        // What BacktestService does: key first (to find a stored run), simulate only if there is none.
        var candles = BacktestData.Synthetic(days: 1);
        var settings = new BacktestSettings { FundingMode = FundingMode.Off, MakerFeeRate = 0.0001m };
        var rules = TestData.BtcRules();

        var keyBefore = BacktestRunKey.Compute(DcaEngine.EngineVersion, DcaConfigSchema.ComputeHash(TestData.Tv1()),
            BacktestRunner.Fingerprint(candles, null, settings), settings, BacktestRunner.EffectiveRules(rules, settings));
        var result = BacktestRunner.Run(TestData.Tv1(), candles, null, rules, settings);

        Assert.That(keyBefore, Is.EqualTo(BacktestRunKey.Of(result)));
        Assert.That(result.Info.Rules.MakerFeeRate, Is.EqualTo(0.0001m));
    }

    [Test]
    public void RunKey_ChangesWithEveryInput_ButNotWithDecimalScale()
    {
        var hash = DcaConfigSchema.ComputeHash(TestData.Tv1());
        var key = BacktestRunKey.Compute("1.0.0", hash, "fp", new BacktestSettings { SlippageBps = 2m }, TestData.BtcRules());

        Assert.Multiple(() =>
        {
            Assert.That(BacktestRunKey.Compute("1.0.0", hash, "fp", new BacktestSettings { SlippageBps = 2.00m }, TestData.BtcRules()), Is.EqualTo(key));
            Assert.That(BacktestRunKey.Compute("1.0.1", hash, "fp", new BacktestSettings { SlippageBps = 2m }, TestData.BtcRules()), Is.Not.EqualTo(key));
            Assert.That(BacktestRunKey.Compute("1.0.0", "other", "fp", new BacktestSettings { SlippageBps = 2m }, TestData.BtcRules()), Is.Not.EqualTo(key));
            Assert.That(BacktestRunKey.Compute("1.0.0", hash, "fp2", new BacktestSettings { SlippageBps = 2m }, TestData.BtcRules()), Is.Not.EqualTo(key));
            Assert.That(BacktestRunKey.Compute("1.0.0", hash, "fp", new BacktestSettings { SlippageBps = 3m }, TestData.BtcRules()), Is.Not.EqualTo(key));
            Assert.That(BacktestRunKey.Compute("1.0.0", hash, "fp", new BacktestSettings { SlippageBps = 2m }, TestData.BtcRules(maintenanceMarginRate: 0.01m)), Is.Not.EqualTo(key));
        });
    }

    // ---------------------------------------------------------------- cycle levels

    [Test]
    public void CycleLevels_FollowEveryEntryFill()
    {
        // Scenario S4 (pessimistic): base at 80 000, MO 1 at 78 800 in the second candle, then the moved TP (80 315.2).
        var candles = BacktestData.Candles(
            (80000m, 80000m, 79990m, 80000m),
            (80000m, 81000m, 78000m, 80000m));
        var result = BacktestRunner.Run(TestData.Tv1(), candles, null, TestData.BtcRules(),
            new BacktestSettings { FundingMode = FundingMode.Off, IntrabarModel = IntrabarModel.Pessimistic });

        var levels = BacktestCycleLevels.Compute(result, TestData.Tv1());

        var cycle = result.Cycles.Single();
        Assert.That(levels, Has.Count.EqualTo(2));
        Assert.That(levels[0].AveragePrice, Is.EqualTo(80000m));
        Assert.That(levels[0].TakeProfitPrice, Is.EqualTo(80800m));
        Assert.That(levels[1].TakeProfitPrice, Is.EqualTo(80315.2m), "the same TP the engine moved to (S4)");
        Assert.That(levels[1].AveragePrice, Is.LessThan(80000m).And.GreaterThan(78800m));
        Assert.That(levels[0].To, Is.EqualTo(levels[1].From), "consecutive within the cycle");
        Assert.That(levels[1].To, Is.EqualTo(cycle.ClosedAt));
        Assert.That(levels.Select(l => l.Cycle), Is.All.EqualTo(cycle.Number));
    }

    [Test]
    public void CycleLevels_OfAnOpenCycle_RunToTheEndOfTheData()
    {
        // Price only falls: base and MO 1-2 fill, the TP is never reached.
        var candles = BacktestData.Candles((80000m, 80000m, 77000m, 77000m));
        var result = BacktestRunner.Run(TestData.Tv1(), candles, null, TestData.BtcRules(), NoFunding);

        var levels = BacktestCycleLevels.Compute(result, TestData.Tv1());

        Assert.That(result.Cycles, Is.Empty);
        Assert.That(levels, Is.Not.Empty);
        Assert.That(levels[^1].To, Is.EqualTo(result.Info.To));
    }

    [Test]
    public void CycleLevels_ForAShort_HaveTheTakeProfitBelowTheAverage()
    {
        var result = BacktestRunner.Run(TestData.Tv1(TradeDirection.Short), BacktestData.Synthetic(days: 2), null, TestData.BtcRules(), NoFunding);

        var levels = BacktestCycleLevels.Compute(result, TestData.Tv1(TradeDirection.Short));

        Assert.That(levels, Is.Not.Empty);
        Assert.That(levels.All(l => l.TakeProfitPrice < l.AveragePrice), Is.True);
        Assert.That(levels.All(l => l.To >= l.From), Is.True);
    }
}
