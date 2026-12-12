using System.Diagnostics;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Gates;
using CryptoManager.Net.Bots.Market;
using CryptoManager.Net.Bots.Optimization;

namespace CryptoManager.Net.Bots.Indicators.Tests;

/// <summary>I4: indicator conditions in the optimizer - the features computed once per job and shared by all candidates.</summary>
public class OptimizerFeatureTests
{
    private static readonly BacktestSettings Settings = new() { FundingMode = FundingMode.Off };

    private static SymbolTradingRules Rules() => new(TickSize: 0.1m, QtyStep: 0.001m, MinQty: 0.001m, MinNotional: 5m, MaxLeverage: 100m,
        MaintenanceMarginRate: 0.005m, MakerFeeRate: 0.0002m, TakerFeeRate: 0.00055m);

    /// <summary>RSI(14)@15m &lt; 40 as the template's entry condition; 20 days of history before 10 days of period.</summary>
    private static (DcaBotConfig Template, CandleSeries History, CandleSeries Period) Setup()
    {
        var gate = new IndicatorThresholdSpec(FeatureDefinition.Parse("rsi(14)@15m"), ComparisonOperator.LessThan, 40m);
        var template = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with
        {
            Risk = new RiskSettings { PumpDump = new PumpDumpSettings { Enabled = false } },
            EntryGates = [gate.ToDefinition()]
        };
        var history = Minutes.RandomWalk(30 * 1440, seed: 21);
        return (template, history, Minutes.From(history, Minutes.T0.AddDays(20)));
    }

    private static OptimizationJob Job(DcaBotConfig template, CandleSeries period, IFeatureContextSource source, int threads = 8)
        => new()
        {
            Template = template,
            Candles = period,
            Rules = Rules(),
            Settings = Settings,
            Objective = new OptimizationObjective(limits: new OptimizationLimits { MinCycles = 2 }),
            Budget = 40,
            MaxDegreeOfParallelism = threads,
            MarketContext = source
        };

    private static IEnumerable<string> Trace(OptimizationResult result)
        => result.Evaluations.Select(e => $"{e.Id} {e.Stage} {e.Part} {e.ConfigHash[..12]} {e.Status} {e.Score} " +
                                          (e.Metrics == null ? "-" : BacktestResultSerializer.SerializeMetrics(e.Metrics)));

    [Test]
    public void SharedFeatures_GiveTheSameResults_AsAProviderPerRun()
    {
        var (template, history, period) = Setup();
        var universe = ParameterSpace.FeatureUniverse(template);
        var shared = new IndicatorMarketContextProvider(history, universe, parallel: true);

        var withShared = OptimizationRunner.Run(Job(template, period, shared));
        var perRun = new PerRunSource(history, universe);
        var withPerRun = OptimizationRunner.Run(Job(template, period, perRun));

        Assert.That(perRun.Created, Is.GreaterThan(1), "the comparison computed features per run");
        Assert.That(Trace(withPerRun), Is.EqualTo(Trace(withShared)), "same evaluations, scores and metrics");
        Assert.That(withShared.Evaluations.Count(e => e.Status == CandidateStatus.Evaluated), Is.GreaterThan(0));
        var conditions = withShared.Evaluations.Select(e => ParameterSpace.ConditionsText(e.Config)).Distinct().ToList();
        Assert.That(conditions, Has.Count.GreaterThan(3), "the search varied the condition");
        Assert.That(conditions, Has.Some.EqualTo(string.Empty), "and switched it off");

        // The whole-period run key is that of a backtest with the job's features.
        var best = withShared.Best!;
        var backtest = BacktestRunner.Run(best.Config, period, null, Rules(), Settings, shared);
        Assert.That(best.RunKey, Is.EqualTo(BacktestRunKey.Of(backtest)));
        Assert.That(BacktestResultSerializer.SerializeMetrics(best.Metrics!), Is.EqualTo(BacktestResultSerializer.SerializeMetrics(backtest.Metrics)));
    }

    [Test]
    public void TheSearch_IsDeterministic_WithOneOrEightThreads()
    {
        var (template, history, period) = Setup();
        var shared = new IndicatorMarketContextProvider(history, ParameterSpace.FeatureUniverse(template));

        var one = OptimizationRunner.Run(Job(template, period, shared, threads: 1));
        var eight = OptimizationRunner.Run(Job(template, period, shared, threads: 8));

        Assert.That(Trace(eight), Is.EqualTo(Trace(one)));
        Assert.That(eight.Ranking.Select(e => e.Id), Is.EqualTo(one.Ranking.Select(e => e.Id)));
    }

    [Test]
    public void AView_ReadsTheSameValues_AsItsSource()
    {
        var (template, history, _) = Setup();
        var universe = ParameterSpace.FeatureUniverse(template);
        var source = new IndicatorMarketContextProvider(history, universe);
        var rsi = FeatureDefinition.Parse("rsi(21)@1h");
        var view = source.For([rsi]);

        Assert.That(view.Identity, Is.EqualTo(source.Identity));
        foreach (var minute in new[] { 3 * 1440, 12 * 1440 + 37, 29 * 1440 })
        {
            var time = Minutes.T0.AddMinutes(minute);
            var features = view.GetContext(time)!.Features;
            Assert.That(features.Keys, Is.EquivalentTo(source.GetContext(time)!.Features.ContainsKey(rsi.Name) ? new[] { rsi.Name } : []));
            if (features.TryGetValue(rsi.Name, out var value))
            {
                Assert.That(value, Is.EqualTo(source.GetContext(time)!.Features[rsi.Name]));
            }
        }

        Assert.That(() => source.For([FeatureDefinition.Parse("rsi(99)@1h")]), Throws.ArgumentException);
    }

    [Test]
    public void Memory_OfAYearsFeatures()
    {
        // RSI threshold: 4 periods × 3 intervals = 12 series over one year plus the longest warm-up (RSI 28 on 4h: 94 days).
        var template = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with
        {
            EntryGates = [new IndicatorThresholdSpec(FeatureDefinition.Parse("rsi(14)@1h"), ComparisonOperator.LessThan, 35m).ToDefinition()]
        };
        var universe = ParameterSpace.FeatureUniverse(template);
        var minutes = Minutes.RandomWalk((365 + 95) * 1440, seed: 5);

        var watch = Stopwatch.StartNew();
        var provider = new IndicatorMarketContextProvider(minutes, universe, parallel: true);
        watch.Stop();

        TestContext.Out.WriteLine($"{universe.Count} Merkmale über {minutes.Count:N0} Minuten: {provider.MemoryBytes / 1024.0:N0} KiB, {watch.ElapsedMilliseconds} ms");
        // Measured 27.10.2026: 5.3 MiB, ~0.4 s. The four 15m series dominate: 44 000 candles × (8 + 16) bytes each; per
        // minute it would be 12 × 662 400 × 24 bytes = 182 MiB.
        Assert.That(universe, Has.Count.EqualTo(12));
        Assert.That(provider.MemoryBytes, Is.LessThan(8 * 1024 * 1024), "a value per candle of the interval, not per minute");
    }

    /// <summary>The comparison: a provider of its own for every run, over the same series.</summary>
    private sealed class PerRunSource(CandleSeries minutes, IReadOnlyList<FeatureDefinition> universe) : IFeatureContextSource
    {
        private int _created;

        public int Created => _created;

        public IReadOnlyList<FeatureDefinition> Definitions => universe;

        public IMarketContextProvider For(IReadOnlyCollection<FeatureDefinition> features)
        {
            Interlocked.Increment(ref _created);
            return new IndicatorMarketContextProvider(minutes, features);
        }
    }
}
