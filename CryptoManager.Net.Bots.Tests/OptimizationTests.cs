using System.Diagnostics;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Optimization;
using CryptoManager.Net.Bots.Parameters;

namespace CryptoManager.Net.Bots.Tests;

public class ParameterSpaceTests
{
    private const decimal Price = 50_000m;

    private static IEnumerable<(string Name, DcaBotConfig Template)> Templates()
    {
        yield return ("Standard 10x Cross", DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"));
        yield return ("TV-1 10x Isolated", TestData.Tv1());
        yield return ("Short 20x Isolated", TestData.Tv1() with { Direction = TradeDirection.Short, Leverage = 20m });
        yield return ("TV-1 mit Impuls-Trailing", WithImpulse(TestData.Tv1()));
        yield return ("TV-1 mit Impuls und Wiedereinstieg", TestData.Tv1() with
        {
            Dynamics = new DynamicsSettings { ImpulseTrailing = new ImpulseTrailingSettings(), Reentry = new ReentrySettings { MaxWaitMinutes = 120 } }
        });
    }

    private static DcaBotConfig WithImpulse(DcaBotConfig config, decimal floorBufferPct = 0.3m)
        => config with { Dynamics = new DynamicsSettings { ImpulseTrailing = new ImpulseTrailingSettings { FloorBufferPct = floorBufferPct } } };

    /// <summary>A latin hypercube sample and plain random points - both reach the corners of the space.</summary>
    private static IEnumerable<ParameterVector> Vectors(ParameterSpace space, int count)
    {
        var random = new DeterministicRandom(7);
        foreach (var vector in LatinHypercube.Sample(space, count, random))
        {
            yield return vector;
        }

        for (var i = 0; i < count; i++)
        {
            yield return new ParameterVector(space.Dimensions.Select(d => random.Next(d.Count)));
        }
    }

    [Test]
    public void Dimensions_AreTheCatalogsSearchSpace_WithoutTheLeverage()
    {
        var space = ParameterSpace.Create(TestData.Tv1(), Price, TestData.BtcRules());

        Assert.That(space.Dimensions.Select(d => d.Path), Is.EqualTo(new[]
        {
            DcaParameterCatalog.BaseSharePath, "averaging.count", DcaParameterCatalog.CoveragePath, "averaging.stepMultiplier", "averaging.amountMultiplier",
            "averaging.maxActive", "takeProfit.mode", "takeProfit.pct", "takeProfit.trailingActivationPct", "takeProfit.trailingDeviationPct", "stopLoss.enabled",
            "stopLoss.pct", "risk.pumpDump.enabled", "risk.pumpDump.windowMinutes", "risk.pumpDump.thresholdPct", "risk.pumpDump.cooldownMinutes", "cycleCooldownSeconds"
        }));
        Assert.That(space.Dimensions[space.IndexOf("takeProfit.mode")].Values, Is.EqualTo(new object[] { TakeProfitMode.Regular, TakeProfitMode.Trailing }));
        Assert.That(space.Dimensions[space.IndexOf("averaging.count")].Count, Is.EqualTo(16));
    }

    [Test]
    public void TheTemplate_IsAPointOfTheSpace()
    {
        var template = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT");
        var space = ParameterSpace.Create(template, Price, TestData.BtcRules());

        Assert.That(DcaConfigSchema.ComputeHash(space.ToConfig(space.Default)), Is.EqualTo(DcaConfigSchema.ComputeHash(template)));
    }

    [Test]
    public void EveryCandidate_IsValid_AndKeepsTheDerivedRules()
    {
        foreach (var (name, template) in Templates())
        {
            var space = ParameterSpace.Create(template, Price, TestData.BtcRules());
            foreach (var vector in Vectors(space, 300))
            {
                var config = space.ToConfig(vector);
                var label = $"{name}: {vector}";
                var issues = space.Validate(vector).Issues;

                Assert.That(issues.Where(i => i.Severity == ValidationSeverity.Error).Select(i => $"{i.Code} {i.Message}"), Is.Empty, label);
                Assert.That((config.Exchange, config.Symbol, config.Direction, config.Leverage, config.MarginMode),
                    Is.EqualTo((template.Exchange, template.Symbol, template.Direction, template.Leverage, template.MarginMode)), label);
                Assert.That(config.InitialMargin, Is.EqualTo(template.InitialMargin), $"{label}: base + averaging = the fixed margin");
                Assert.That(config.Averaging.MaxActive, Is.LessThanOrEqualTo(Math.Max(1, config.Averaging.Count)), label);
                if (config.Averaging.Count == 0)
                {
                    Assert.That(config.Averaging.Margin, Is.EqualTo(0m), $"{label}: without averaging orders the whole margin is the base order");
                }

                if (config.TakeProfit.Mode == TakeProfitMode.Trailing)
                {
                    Assert.That(config.TakeProfit.TrailingDeviationPct, Is.LessThan(config.TakeProfit.TrailingActivationPct), label);
                }
                else
                {
                    Assert.That(config.TakeProfit.TrailingActivationPct, Is.Null, label);
                }

                if (config.StopLoss.Enabled)
                {
                    Assert.That(issues.Where(i => i.Code == "V05").Select(i => i.Message), Is.Empty, $"{label}: stop loss behind the last order, before the liquidation");
                }
            }
        }
    }

    [Test]
    public void VectorToConfig_RoundTripIsStable()
    {
        foreach (var (name, template) in Templates())
        {
            var space = ParameterSpace.Create(template, Price, TestData.BtcRules());
            foreach (var vector in Vectors(space, 200))
            {
                var config = space.ToConfig(vector);
                var again = space.ToConfig(space.FromConfig(config));
                Assert.That(DcaConfigSchema.ComputeHash(again), Is.EqualTo(DcaConfigSchema.ComputeHash(config)), $"{name}: {vector}");
            }
        }
    }

    [Test]
    public void FieldsWithoutEffect_GiveTheSameConfiguration()
    {
        var space = ParameterSpace.Create(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"), Price, TestData.BtcRules());
        var noStopLoss = space.Default.With(space.IndexOf("stopLoss.enabled"), 0);

        // The stop loss distance doesn't matter while the stop loss is off.
        Assert.That(space.ConfigHash(noStopLoss.With(space.IndexOf("stopLoss.pct"), 3)), Is.EqualTo(space.ConfigHash(noStopLoss.With(space.IndexOf("stopLoss.pct"), 40))));
        // Neither do the trailing values of a regular take profit.
        var regular = space.Default;
        Assert.That(space.ConfigHash(regular.With(space.IndexOf("takeProfit.trailingActivationPct"), 0)),
            Is.EqualTo(space.ConfigHash(regular.With(space.IndexOf("takeProfit.trailingActivationPct"), 50))));

        // Nor the multipliers with a single averaging order (they act from the second on) - seen live in O3: 50
        // variants with identical results, and an amount multiplier > 2 drew the martingale penalty (V08).
        var oneOrder = space.Default.With(space.IndexOf("averaging.count"), 1);
        var steep = oneOrder.With(space.IndexOf("averaging.stepMultiplier"), 15).With(space.IndexOf("averaging.amountMultiplier"), 28);
        Assert.That(space.ConfigHash(steep), Is.EqualTo(space.ConfigHash(oneOrder.With(space.IndexOf("averaging.stepMultiplier"), 0).With(space.IndexOf("averaging.amountMultiplier"), 0))));
        Assert.That(space.ToConfig(steep).Averaging.AmountMultiplier, Is.EqualTo(1m));
        Assert.That(space.Validate(steep).Issues.Select(i => i.Code), Does.Not.Contain("V08"));
        Assert.That(space.ToConfig(space.Default.With(space.IndexOf("averaging.count"), 2).With(space.IndexOf("averaging.amountMultiplier"), 28)).Averaging.AmountMultiplier,
            Is.EqualTo(2.4m), "two orders: the multiplier counts");
    }

    [Test]
    public void ImpulseTrailing_KeepsTheTakeProfitRegular_AboveTheFloorBuffer()
    {
        var space = ParameterSpace.Create(WithImpulse(TestData.Tv1(), floorBufferPct: 0.5m), Price, TestData.BtcRules());
        var mode = space.IndexOf("takeProfit.mode");
        var pct = space.IndexOf("takeProfit.pct");

        // Trailing would be V01 next to the block - the vector is the regular one with the same percentage.
        Assert.That(space.ConfigHash(space.Default.With(mode, 1)), Is.EqualTo(space.ConfigHash(space.Default.With(mode, 0))));
        // The grid starts at 0.3 % - at or below the 0.5 % buffer it becomes the next step above.
        Assert.That(space.ToConfig(space.Default.With(pct, 0)).TakeProfit.Pct, Is.EqualTo(0.55m));
        Assert.That(space.ToConfig(space.Default.With(pct, 4)).TakeProfit.Pct, Is.EqualTo(0.55m));
        Assert.That(space.ToConfig(space.Default.With(pct, 5)).TakeProfit.Pct, Is.EqualTo(0.55m));
        Assert.That(space.ToConfig(space.Default.With(pct, 6)).TakeProfit.Pct, Is.EqualTo(0.6m));
        Assert.That(space.ToConfig(space.Default.With(pct, 0)).Dynamics, Is.EqualTo(space.Template.Dynamics), "the block itself stays as set");
    }
}

public class OptimizationRunnerTests
{
    private static readonly BacktestSettings Settings = new() { FundingMode = FundingMode.Off };

    private static OptimizationJob Job(int days = 3, int budget = 48, ulong seed = 1, int threads = 8, DcaBotConfig? template = null, SymbolTradingRules? rules = null)
        => new()
        {
            Template = template ?? DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"),
            Candles = BacktestData.Synthetic(days),
            Rules = rules ?? TestData.BtcRules(),
            Settings = Settings,
            Objective = new OptimizationObjective(limits: new OptimizationLimits { MinCycles = 3 }),
            Budget = budget,
            Seed = seed,
            MaxDegreeOfParallelism = threads
        };

    private static IEnumerable<string> Trace(OptimizationResult result)
        => result.Evaluations.Select(e => $"{e.Id} {e.Stage} {e.Part} {e.ConfigHash[..12]} {e.Status} {e.Score}");

    [Test]
    public void SameSeed_SameCandidatesAndRanking_WithOneOrEightThreads()
    {
        var one = OptimizationRunner.Run(Job(threads: 1));
        var eight = OptimizationRunner.Run(Job(threads: 8));
        var again = OptimizationRunner.Run(Job(threads: 8));
        var otherSeed = OptimizationRunner.Run(Job(seed: 2));

        Assert.That(one.Runs, Is.EqualTo(48));
        Assert.That(Trace(eight), Is.EqualTo(Trace(one)));
        Assert.That(Trace(again), Is.EqualTo(Trace(one)));
        Assert.That(eight.Ranking.Select(e => e.Id), Is.EqualTo(one.Ranking.Select(e => e.Id)));
        Assert.That(Trace(otherSeed), Is.Not.EqualTo(Trace(one)));

        Assert.That(one.Evaluations.Select(e => e.Stage).Distinct(),
            Is.EqualTo(new[] { OptimizationStage.Screening, OptimizationStage.Narrowing, OptimizationStage.Final, OptimizationStage.Refinement }));
        Assert.That(one.Ranking.All(e => e.Part.IsWhole && e.Status == CandidateStatus.Evaluated), Is.True);
        Assert.That(one.Ranking.Select(e => e.Score), Is.Ordered.Descending);
    }

    [Test]
    public void TheWholePeriodRunKey_IsTheNormalBacktestsKey()
    {
        var job = Job(budget: 24);
        var result = OptimizationRunner.Run(job);
        var best = result.Best!;
        var normal = BacktestRunner.Run(best.Config, job.Candles, null, job.Rules, job.Settings);

        Assert.That(best.RunKey, Is.EqualTo(BacktestRunKey.Of(normal)));
        Assert.That(BacktestResultSerializer.SerializeMetrics(best.Metrics!), Is.EqualTo(BacktestResultSerializer.SerializeMetrics(normal.Metrics)),
            "the metrics-only run of the optimizer equals the full backtest");
    }

    [Test]
    public void IdenticalCandidates_AreComputedOnce()
    {
        CandidateEvaluation[] reported = [];
        var job = Job() with
        {
            StrategyFactory = space =>
            {
                var noStopLoss = space.Default.With(space.IndexOf("stopLoss.enabled"), 0);
                var sameConfig = noStopLoss.With(space.IndexOf("stopLoss.pct"), 20); // only an ineffective field differs
                return new ListStrategy([[noStopLoss, noStopLoss], [sameConfig]], evaluations => reported = [.. reported, .. evaluations]);
            }
        };

        var result = OptimizationRunner.Run(job);

        Assert.That(result.Runs, Is.EqualTo(1));
        Assert.That(result.Evaluations, Has.Count.EqualTo(1));
        Assert.That(reported.Select(e => e.Id), Is.EqualTo(new[] { 0, 0, 0 }), "each request gets the one evaluation");
    }

    [Test]
    public void InvalidCandidates_AreReportedButNeverRun_AndTheSearchEnds()
    {
        // Leverage 10x above the symbol's maximum of 5x (V03) - nothing on the grid repairs that.
        var result = OptimizationRunner.Run(Job(budget: 20, rules: TestData.BtcRules(maxLeverage: 5m)));

        Assert.That(result.Runs, Is.EqualTo(0));
        Assert.That(result.Evaluations, Is.Not.Empty);
        Assert.That(result.Evaluations.All(e => e.Status == CandidateStatus.Invalid && e.Metrics == null && e.IssueCodes.Contains("V03")), Is.True);
        Assert.That(result.Evaluations[0].ExclusionReason, Does.StartWith("V03"));
        Assert.That(result.Ranking, Is.Empty);
    }

    [Test]
    public void Cancelling_ReturnsTheBestCandidatesSoFar()
    {
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p =>
        {
            if (p.Best != null)
            {
                cts.Cancel();
            }
        });

        var result = OptimizationRunner.Run(Job(budget: 200), progress, cts.Token);

        Assert.That(result.Cancelled, Is.True);
        Assert.That(result.Runs, Is.LessThan(200));
        Assert.That(result.Best, Is.Not.Null);
        Assert.That(result.Best!.Score, Is.EqualTo(result.Evaluations.Where(e => e.Part.IsWhole && e.Score != null).Max(e => e.Score)));
    }

    [Test]
    public void CancellingDuringABatch_DropsThatBatch_WithoutAnException()
    {
        // 16 runs on a third of 30 days take far longer than 100 ms - the token fires inside the first batch.
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var result = OptimizationRunner.Run(Job(days: 30, budget: 200), null, cts.Token);

        Assert.That(result.Cancelled, Is.True);
        Assert.That(result.Runs, Is.LessThan(200));
        Assert.That(result.Evaluations.Count(e => e.Status != CandidateStatus.Invalid), Is.EqualTo(result.Runs), "only complete batches are in the result");
        Assert.That(result.Evaluations.All(e => e.Status == CandidateStatus.Invalid || e.Metrics != null), Is.True);
    }

    [Test]
    public void TheOptimizer_FindsAClearlyBetterConfiguration_ThanTheDefault()
    {
        // 30 days of sine + trend (as in P4), budget "Schnell" (200 runs).
        var job = Job(days: 30, budget: 200) with { Objective = new OptimizationObjective() };
        var template = job.Template;
        var defaultRun = BacktestRunner.Run(template, job.Candles, null, job.Rules, job.Settings);
        var space = ParameterSpace.Create(template, job.Candles.Open(0), job.Rules);
        var defaultScore = job.Objective.Score(defaultRun.Metrics, space.Validate(space.Default).Issues, PeriodPart.Whole).Score!.Value;

        var watch = Stopwatch.StartNew();
        var result = OptimizationRunner.Run(job);
        watch.Stop();

        var best = result.Best!;
        TestContext.Out.WriteLine($"Budget Schnell (200) über 30 Tage synthetisch: {watch.Elapsed.TotalSeconds:0.0} s, {result.Runs} Läufe, " +
                                  $"{result.Evaluations.Count} Auswertungen ({Environment.ProcessorCount} Kerne); bester Score {best.Score:0.00} " +
                                  $"(Netto {best.Metrics!.NetProfitPct:0.00} %, Drawdown {best.Metrics.MaxDrawdownPct:0.00} %, {best.Metrics.Cycles} Zyklen) gegenüber " +
                                  $"Standard {defaultScore:0.00} (Netto {defaultRun.Metrics.NetProfitPct:0.00} %, Drawdown {defaultRun.Metrics.MaxDrawdownPct:0.00} %)");
        var c = best.Config;
        TestContext.Out.WriteLine($"Beste Konfiguration: Basis {c.BaseOrder.Margin} / Nachkauf {c.Averaging.Margin} USDT, {c.Averaging.Count} Nachkäufe à {c.Averaging.StepPct} % " +
                                  $"(×{c.Averaging.StepMultiplier} / ×{c.Averaging.AmountMultiplier}, max. {c.Averaging.MaxActive} aktiv), TP {c.TakeProfit.Mode} {c.TakeProfit.Pct} %, " +
                                  $"SL {(c.StopLoss.Enabled ? c.StopLoss.Pct + " %" : "aus")}");

        Assert.That(result.Runs, Is.EqualTo(200));
        Assert.That(best.Score, Is.GreaterThan(defaultScore * 1.5m));
        Assert.That(result.ParetoFront, Is.Not.Empty);
        Assert.That(result.ParetoFront.Contains(best) || result.ParetoFront.Any(p => p.Metrics!.NetProfitPct >= best.Metrics.NetProfitPct), Is.True);
    }

    /// <summary>Proposes fixed batches of whole-period candidates.</summary>
    private sealed class ListStrategy(IReadOnlyList<ParameterVector[]> batches, Action<IReadOnlyList<CandidateEvaluation>> onReport) : IOptimizationStrategy
    {
        private int _next;

        public IReadOnlyList<CandidateRequest> Propose(int maxCount)
            => _next < batches.Count ? batches[_next++].Select(v => new CandidateRequest(v, PeriodPart.Whole, OptimizationStage.Refinement)).ToList() : [];

        public void Report(IReadOnlyList<CandidateEvaluation> evaluations) => onReport(evaluations);
    }

    private sealed class SyncProgress(Action<OptimizationProgress> report) : IProgress<OptimizationProgress>
    {
        public void Report(OptimizationProgress value) => report(value);
    }
}

public class OptimizationObjectiveTests
{
    private static BacktestMetrics Metrics(decimal netPct = 20m, decimal drawdownPct = 10m, int cycles = 20, bool liquidated = false, decimal? distance = 15m)
        => new()
        {
            From = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            To = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            NetProfitPct = netPct,
            MaxDrawdownPct = drawdownPct,
            Cycles = cycles,
            Liquidated = liquidated,
            MinLiquidationDistancePct = distance,
            AveragingDepthHistogram = [0]
        };

    private static readonly IReadOnlyList<ValidationIssue> NoIssues = [];

    [Test]
    public void Goals_GiveTheirNumbers()
    {
        Assert.That(new OptimizationObjective().Score(Metrics(), NoIssues, PeriodPart.Whole).Score, Is.EqualTo(18m), "20 · (1 − 0.1)");
        Assert.That(new OptimizationObjective(OptimizationGoal.MaxProfit).Score(Metrics(), NoIssues, PeriodPart.Whole).Score, Is.EqualTo(20m));
        Assert.That(new OptimizationObjective(OptimizationGoal.MinDrawdown).Score(Metrics(), NoIssues, PeriodPart.Whole).Score, Is.EqualTo(-10m));
        Assert.That(new OptimizationObjective(OptimizationGoal.MinDrawdown, new OptimizationLimits { MinNetProfitPct = 25m })
            .Score(Metrics(), NoIssues, PeriodPart.Whole).ExclusionReason, Is.EqualTo("Rendite unter 25 %"));
    }

    [Test]
    public void HardLimits_Exclude()
    {
        var objective = new OptimizationObjective(limits: new OptimizationLimits { MaxDrawdownPct = 8m, MinLiquidationDistancePct = 20m, MinCycles = 10 });

        Assert.That(objective.Score(Metrics(liquidated: true), NoIssues, PeriodPart.Whole).ExclusionReason, Is.EqualTo("liquidiert"));
        Assert.That(objective.Score(Metrics(), NoIssues, PeriodPart.Whole).ExclusionReason, Is.EqualTo("Drawdown über 8 %"));
        Assert.That(objective.Score(Metrics(drawdownPct: 5m), NoIssues, PeriodPart.Whole).ExclusionReason, Is.EqualTo("Liquidationsabstand unter 20 %"));
        Assert.That(objective.Score(Metrics(drawdownPct: 5m, distance: 25m, cycles: 9), NoIssues, PeriodPart.Whole).ExclusionReason, Is.EqualTo("weniger als 10 Zyklen"));
        Assert.That(objective.Score(Metrics(drawdownPct: 5m, distance: 25m, cycles: 4), NoIssues, new PeriodPart(1, 3)).Score, Is.Not.Null,
            "a third of the period needs a third of the cycles (rounded up: 4)");
    }

    [Test]
    public void RiskWarnings_ArePenalties_TheFixedOnesNot()
    {
        var objective = new OptimizationObjective(OptimizationGoal.MaxProfit);
        IReadOnlyList<ValidationIssue> warnings =
        [
            new("V07", ValidationSeverity.Warning, "TP unter den Gebühren"),
            new("V08", ValidationSeverity.Warning, "Martingale"),
            new("V03", ValidationSeverity.Warning, "Hebel über 10x")
        ];

        Assert.That(objective.Score(Metrics(), warnings, PeriodPart.Whole).Score, Is.EqualTo(18m), "20 − 2 · 5 % · 20; V03 is the user's leverage");
        Assert.That(objective.Score(Metrics(netPct: -10m), warnings, PeriodPart.Whole).Score, Is.EqualTo(-11m), "a penalty lowers a negative score too");
    }
}

public class ParetoFrontTests
{
    [Test]
    public void KeepsTheNonDominatedPoints_SortedByDrawdown()
    {
        (string Name, decimal Profit, decimal Drawdown)[] points =
            [("A", 10m, 5m), ("B", 8m, 3m), ("C", 9m, 6m), ("D", 10m, 5m), ("E", 2m, 1m), ("F", 1m, 2m)];

        var front = ParetoFront.Of(points, p => p.Profit, p => p.Drawdown).Select(p => p.Name);

        Assert.That(front, Is.EqualTo(new[] { "E", "B", "A", "D" }), "C is beaten by A, F by E; equal points stay");
    }
}

public class DeterministicRandomTests
{
    [Test]
    public void SameSeed_SameSequence_FixedForEverVersion()
    {
        var a = new DeterministicRandom(42);
        var b = new DeterministicRandom(42);
        var sequence = Enumerable.Range(0, 5).Select(_ => a.NextUInt64()).ToList();

        Assert.That(Enumerable.Range(0, 5).Select(_ => b.NextUInt64()), Is.EqualTo(sequence));
        // Pinned (computed with an independent BigInt implementation of SplitMix64 + xoshiro256**): a change of the
        // generator would silently change every optimization result.
        Assert.That(sequence.Take(3), Is.EqualTo(new[] { 1546998764402558742UL, 6990951692964543102UL, 12544586762248559009UL }));
        Assert.That(Enumerable.Range(0, 10_000).Select(_ => a.Next(7)).Distinct().Order(), Is.EqualTo(Enumerable.Range(0, 7)));
        Assert.That(Enumerable.Range(0, 1_000).Select(_ => a.NextDouble()).All(x => x is >= 0 and < 1), Is.True);
    }
}
