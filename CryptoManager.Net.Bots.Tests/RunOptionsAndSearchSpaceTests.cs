using System.Diagnostics;
using System.Text.Json;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Parameters;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>O1: metrics-only runs and early abort for the optimizer - they must never change a metric.</summary>
public class BacktestRunOptionsTests
{
    private static readonly BacktestRunOptions MetricsOnly = new() { MetricsOnly = true };

    private static string MetricsJson(BacktestResult result) => BacktestResultSerializer.SerializeMetrics(result.Metrics);

    private static IEnumerable<(string Name, DcaBotConfig Config)> Configs()
    {
        var tv1 = TestData.Tv1();
        yield return ("TV-1", tv1);
        yield return ("Default 10x Cross", DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"));
        yield return ("Short", tv1 with { Direction = TradeDirection.Short });
        yield return ("Trailing TP", tv1 with { TakeProfit = tv1.TakeProfit with { Mode = TakeProfitMode.Trailing, TrailingActivationPct = 1m, TrailingDeviationPct = 0.3m } });
        yield return ("20x Isolated", tv1 with { Leverage = 20m, MarginMode = MarginMode.Isolated });
    }

    [Test]
    public void MetricsOnly_GivesBitIdenticalMetrics_WithoutLists()
    {
        foreach (var (days, trend) in new[] { (3, 5.0), (2, -40.0) })
        {
            var candles = BacktestData.Synthetic(days, trendPct: trend, amplitudePct: 2, periodHours: 4);
            foreach (var (name, config) in Configs())
            {
                foreach (var settings in new[]
                         {
                             new BacktestSettings { FundingMode = FundingMode.Constant },
                             new BacktestSettings { FundingMode = FundingMode.Off, LiquidationTrigger = LiquidationTrigger.MarkPrice, IntrabarModel = IntrabarModel.Pessimistic }
                         })
                {
                    var full = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), settings, markPrices: candles);
                    var lean = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), settings, markPrices: candles, options: MetricsOnly);

                    var label = $"{name}, {days} days, trend {trend} %, {settings.LiquidationTrigger}";
                    Assert.That(MetricsJson(lean), Is.EqualTo(MetricsJson(full)), label);
                    Assert.That(lean.Notices, Is.EqualTo(full.Notices), label);
                    Assert.That(BacktestRunKey.Of(lean), Is.EqualTo(BacktestRunKey.Of(full)), label);
                    Assert.That((lean.Fills.Count, lean.Cycles.Count, lean.EquityCurve.Count), Is.EqualTo((0, 0, 0)), label);
                    Assert.That(full.Fills, Is.Not.Empty, label);
                }
            }
        }
    }

    [Test]
    public void DrawdownLimit_EndsTheRunEarly_AndSaysWhy()
    {
        // 10x isolated long through a 40 % fall: the drawdown runs far beyond 20 %.
        var candles = BacktestData.Synthetic(days: 2, trendPct: -40, amplitudePct: 2, periodHours: 4);
        var config = TestData.Tv1();
        var settings = new BacktestSettings { FundingMode = FundingMode.Off };

        var full = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), settings);
        var aborted = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), settings, options: new() { MaxDrawdownPct = 20m });

        Assert.That(full.Metrics.MaxDrawdownPct, Is.GreaterThan(20m));
        Assert.That(aborted.Metrics.EndReason, Is.EqualTo(BacktestEndReason.DrawdownLimit));
        Assert.That(aborted.Metrics.MaxDrawdownPct, Is.GreaterThan(20m).And.LessThan(full.Metrics.MaxDrawdownPct));
        Assert.That(aborted.Metrics.Candles, Is.LessThan(full.Metrics.Candles));
        Assert.That(aborted.Notices, Has.Some.StartsWith("Drawdown-Grenze 20 % erreicht"));

        var notReached = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), settings, options: new() { MaxDrawdownPct = 1000m });
        Assert.That(MetricsJson(notReached), Is.EqualTo(MetricsJson(full)), "a limit never reached changes nothing");
    }

    [Test]
    public void StopAtLiquidation_EndsARunWhoseEngineWouldGoOn()
    {
        var candles = BacktestData.Candles((80000m, 80000m, 80000m, 80000m), (80000m, 80000m, 70000m, 70000m), (70000m, 90000m, 70000m, 90000m));
        var settings = new BacktestSettings { FundingMode = FundingMode.Off, SlippageBps = 0m };

        var goingOn = Run(new BacktestRunOptions());
        Assert.That((goingOn.Metrics.Liquidated, goingOn.Metrics.EndReason), Is.EqualTo((true, BacktestEndReason.EndOfData)), "liquidated, but the engine goes on");
        var stopped = Run(new BacktestRunOptions { StopAtLiquidation = true });
        Assert.That(stopped.Metrics.EndReason, Is.EqualTo(BacktestEndReason.Liquidated));
        Assert.That(stopped.Metrics.Candles, Is.EqualTo(2), "ends after the liquidation candle");

        // The DCA engine stops itself at a liquidation - unchanged.
        var dca = BacktestRunner.Run(TestData.Tv1() with { Leverage = 20m, MarginMode = MarginMode.Isolated }, BacktestData.Synthetic(days: 2, trendPct: -40),
            null, TestData.BtcRules(), settings, options: new() { StopAtLiquidation = true });
        Assert.That(dca.Metrics.Liquidated, Is.True);
        Assert.That(dca.Metrics.EndReason, Is.EqualTo(BacktestEndReason.BotStopped));
        return;

        BacktestResult Run(BacktestRunOptions options)
            => BacktestRunner.Run(new KeepGoingEngine(), false, 100m, candles, null, TestData.BtcRules(), settings, options: options);
    }

    [Test, Explicit("Benchmark - run manually in Release, prints timings")]
    public void Benchmark_FullVsMetricsOnly_OneYear_SerialAndParallel()
    {
        var candles = BacktestData.Synthetic(days: 365);
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT");
        var settings = new BacktestSettings { FundingMode = FundingMode.Constant };
        BacktestRunner.Run(config, BacktestData.Synthetic(days: 2), null, TestData.BtcRules(), settings); // warm-up
        BacktestRunner.Run(config, BacktestData.Synthetic(days: 2), null, TestData.BtcRules(), settings, options: MetricsOnly);

        foreach (var (label, options) in new[] { ("voll", BacktestRunOptions.Full), ("nur Kennzahlen", MetricsOnly) })
        {
            var watch = Stopwatch.StartNew();
            var single = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), settings, options: options);
            var one = watch.Elapsed;

            // Eight different configurations at once on the ONE shared series.
            watch.Restart();
            var results = new BacktestResult[8];
            Parallel.For(0, 8, i => results[i] = BacktestRunner.Run(config with { TakeProfit = config.TakeProfit with { Pct = 0.6m + 0.1m * i } }, candles, null,
                TestData.BtcRules(), settings, options: options));
            var eight = watch.Elapsed;

            TestContext.Out.WriteLine($"{label}: 1 Lauf {one.TotalMilliseconds:0} ms ({single.Metrics.Cycles} Zyklen); 8 parallel {eight.TotalMilliseconds:0} ms " +
                                      $"= {eight.TotalMilliseconds / 8:0} ms je Lauf ({Environment.ProcessorCount} Kerne)");
            Assert.That(results.All(r => r.Metrics.Candles == candles.Count), Is.True);
        }

        // Where the time goes: the same series through the near-empty hold engine = runner + venue alone.
        var holdWatch = Stopwatch.StartNew();
        HoldBenchmark.Run(config with { Leverage = 1m }, candles, null, TestData.BtcRules(), settings);
        TestContext.Out.WriteLine($"Halten-Engine (Runner + Venue ohne DCA-Logik): {holdWatch.Elapsed.TotalMilliseconds:0} ms");
    }

    /// <summary>Buys at the start and ignores everything after - also its liquidation.</summary>
    private sealed class KeepGoingEngine : IBotEngine<bool>
    {
        public string Version => "keep-going";

        public (bool State, IReadOnlyList<BotCommand> Commands) Handle(bool entered, BotEvent evt) => evt is BotStarted && !entered
            ? (true, [new EnsureMarketSetup(10m, MarginMode.Isolated, OneWay: true), new PlaceOrder(new OrderRef(1, OrderRole.Base, 0, 0), OrderSide.Buy, OrderKind.Market, null, 0.012m, false)])
            : (entered, []);
    }
}

/// <summary>O1: the catalog's search space must be PLAN_Bot-Optimierer.md §3.</summary>
public class DcaSearchSpaceTests
{
    /// <summary>PLAN §3 as data: range or "all values" for every field the optimizer varies directly.</summary>
    private static readonly Dictionary<string, SearchRange?> Plan = new()
    {
        ["averaging.count"] = new(0m, 15m, 1m),
        ["averaging.stepMultiplier"] = new(1m, 2m, 0.05m),
        ["averaging.amountMultiplier"] = new(1m, 2.5m, 0.05m),
        ["averaging.maxActive"] = new(1m, 15m, 1m),
        ["takeProfit.mode"] = null,
        ["takeProfit.pct"] = new(0.3m, 5m, 0.05m),
        ["takeProfit.trailingActivationPct"] = new(0.5m, 5m, 0.05m),
        ["takeProfit.trailingDeviationPct"] = new(0.1m, 2m, 0.05m),
        ["stopLoss.enabled"] = null,
        ["stopLoss.pct"] = new(2m, 30m, 0.5m),
        ["risk.pumpDump.enabled"] = null,
        ["risk.pumpDump.windowMinutes"] = new(5m, 60m, 5m),
        ["risk.pumpDump.thresholdPct"] = new(1m, 8m, 0.5m),
        ["risk.pumpDump.cooldownMinutes"] = new(0m, 240m, 15m),
        ["cycleCooldownSeconds"] = new(0m, 3600m, 60m)
    };

    private static readonly Dictionary<string, SearchRange> PlanDerived = new()
    {
        [DcaParameterCatalog.BaseSharePath] = new(10m, 60m, 5m),
        [DcaParameterCatalog.CoveragePath] = new(2m, 30m, 0.5m)
    };

    [Test]
    public void Catalog_MatchesPlanSection3()
    {
        var searched = DcaParameterCatalog.All
            .Where(d => d.Optimizable && d.SearchVia == null && (d.Search != null || d.Kind is ParameterKind.Enum or ParameterKind.Boolean))
            .ToDictionary(d => d.Path, d => d.Search);
        Assert.That(searched, Is.EquivalentTo(Plan));
        Assert.That(DcaParameterCatalog.DerivedSearch.ToDictionary(d => d.Path, d => d.Search!), Is.EquivalentTo(PlanDerived));

        // Derived from a dimension: margins from the base share, the step from the coverage.
        Assert.That(DcaParameterCatalog.All.Where(d => d.SearchVia != null).ToDictionary(d => d.Path, d => d.SearchVia),
            Is.EquivalentTo(new Dictionary<string, string?>
            {
                ["baseOrder.margin"] = DcaParameterCatalog.BaseSharePath,
                ["averaging.margin"] = DcaParameterCatalog.BaseSharePath,
                ["averaging.stepPct"] = DcaParameterCatalog.CoveragePath
            }));

        // PLAN §3 "fest": the user's choices and the leverage (PLAN §2) - optimizable in the catalog, but without a range.
        var leverage = DcaParameterCatalog.Get("leverage");
        Assert.That((leverage.Optimizable, leverage.Search), Is.EqualTo((true, (SearchRange?)null)));
        foreach (var fixedPath in new[] { "direction", "marginMode", "baseOrder.orderType", "takeProfit.reference", "takeProfit.orderType", "stopLoss.reference",
                     "stopLoss.mode", "startCondition.kind", "risk.reinvestProfit", "risk.maxPrice", "risk.minPrice", "risk.totalProfitTarget.value", "risk.maxTotalLoss.value" })
        {
            Assert.That(DcaParameterCatalog.Get(fixedPath).Optimizable, Is.False, fixedPath);
        }
    }

    [Test]
    public void SearchRanges_LieInsideTheCheckBounds_OnTheInputGrid()
    {
        foreach (var descriptor in DcaParameterCatalog.All.Concat(DcaParameterCatalog.DerivedSearch).Where(d => d.Search != null))
        {
            var range = descriptor.Search!;
            Assert.That(descriptor.Optimizable && descriptor.IsNumeric, Is.True, descriptor.Path);
            Assert.That(range.Min, Is.GreaterThanOrEqualTo(descriptor.Min!.Value), descriptor.Path);
            Assert.That(range.Max, Is.LessThanOrEqualTo(descriptor.Max!.Value).And.GreaterThan(range.Min), descriptor.Path);
            Assert.That((range.Max - range.Min) % range.Step, Is.EqualTo(0m), $"{descriptor.Path}: the grid reaches the maximum");
            if (descriptor.Step is { } inputStep)
            {
                Assert.That(range.Step % inputStep, Is.EqualTo(0m), $"{descriptor.Path}: every grid value can be typed into the panel");
                Assert.That((range.Min - descriptor.Min!.Value) % inputStep, Is.EqualTo(0m), descriptor.Path);
            }

            Assert.That(range.Values().Last(), Is.EqualTo(range.Max), descriptor.Path);
        }

        Assert.That(DcaParameterCatalog.Get("takeProfit.pct").Search!.Values().Count(), Is.EqualTo(95), "0.30, 0.35 … 5.00");
    }

    [Test]
    public void DerivedDefaults_DescribeTheDefaultConfiguration()
    {
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT");
        var share = config.BaseOrder.Margin / (config.BaseOrder.Margin + config.Averaging.Margin) * 100;
        var coverage = config.Averaging.StepPct * Enumerable.Range(0, config.Averaging.Count).Sum(j => (decimal)Math.Pow((double)config.Averaging.StepMultiplier, j));

        Assert.That(DcaParameterCatalog.DerivedSearch.Single(d => d.Path == DcaParameterCatalog.BaseSharePath).DefaultValue, Is.EqualTo(share));
        Assert.That(DcaParameterCatalog.DerivedSearch.Single(d => d.Path == DcaParameterCatalog.CoveragePath).DefaultValue, Is.EqualTo(coverage));
        Assert.That(JsonSerializer.Serialize(DcaParameterCatalog.DerivedSearch.Select(d => d.Path)), Does.Not.Contain("\"averaging"), "no config paths");
    }
}
