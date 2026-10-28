using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Optimization;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>O4 (PLAN_Bot-Optimierer.md §6): walk-forward plan, staggered starts, stability score, the finalists' checks.</summary>
public class RobustnessTests
{
    private static readonly BacktestSettings Settings = new() { FundingMode = FundingMode.Off };

    private static OptimizationJob Job(CandleSeries? candles = null, int budget = 48, int threads = 8, RobustnessSettings? robustness = null)
        => new()
        {
            Template = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"),
            Candles = candles ?? BacktestData.Synthetic(8),
            Rules = TestData.BtcRules(),
            Settings = Settings,
            Objective = new OptimizationObjective(limits: new OptimizationLimits { MinCycles = 3 }),
            Budget = budget,
            MaxDegreeOfParallelism = threads,
            Robustness = robustness ?? new RobustnessSettings { Finalists = 4, StaggeredStarts = 3 }
        };

    private static IEnumerable<string> Trace(IEnumerable<CandidateEvaluation> evaluations)
        => evaluations.Select(e => $"{e.Id} {e.Stage} {e.Part} {e.ConfigHash[..12]} {e.Status} {e.Score}");

    // ================================================================ plan

    [TestCase(43_200, 4)]
    [TestCase(43_201, 4)]
    [TestCase(7, 3)]
    [TestCase(1_000, 5)]
    public void Sections_AreGapFree_WithoutOverlap_AndCoverThePeriod(int count, int n)
    {
        var plan = WalkForwardPlan.For(new RobustnessSettings { Sections = n });
        var indices = plan.Sections.Select(s => s.Indices(count)).ToList();

        Assert.That(indices, Has.Count.EqualTo(n));
        Assert.That(indices[0].From, Is.Zero);
        Assert.That(indices[^1].To, Is.EqualTo(count));
        for (var k = 1; k < n; k++)
        {
            Assert.That(indices[k].From, Is.EqualTo(indices[k - 1].To), $"section {k + 1} starts where {k} ends");
        }

        Assert.That(indices.Sum(i => i.To - i.From), Is.EqualTo(count));
        Assert.That(plan.Test, Is.EqualTo(plan.Sections[^1]));
        Assert.That(plan.Main.Indices(count), Is.EqualTo((0, indices[^1].From)), "the search ends where the test section begins");
        Assert.That(plan.Halving[^1], Is.EqualTo(plan.Main));
        Assert.That(plan.Parts, Does.Not.Contain(PeriodPart.Whole), "nothing runs on the whole period");
    }

    [Test]
    public void WithFourSections_SuccessiveHalvingRunsOnOneTwoAndThreeSections()
    {
        var plan = WalkForwardPlan.For(new RobustnessSettings());

        Assert.That(plan.Halving.Select(p => p.ToString()), Is.EqualTo(new[] { "1/4", "1/2", "3/4" }));
        Assert.That(plan.Sections.Select(p => p.ToString()), Is.EqualTo(new[] { "1/4", "1-2/4", "2-3/4", "3-4/4" }));
        Assert.That(plan.Starts.Select(p => p.ToString()), Is.EqualTo(new[] { "3-120/160", "3-60/80", "9-120/160", "3-30/40" }));
        Assert.That(WalkForwardPlan.For(new RobustnessSettings { WalkForward = false }).Main, Is.EqualTo(PeriodPart.Whole));
        Assert.That(WalkForwardPlan.For(null).Halving.Select(p => p.ToString()), Is.EqualTo(new[] { "1/3", "2/3", "1" }), "without checks as in O3");
    }

    [Test]
    public void PeriodPart_ReadsItsTexts_AlsoThoseStoredBeforeO4()
    {
        foreach (var part in new[] { PeriodPart.Whole, new PeriodPart(1, 3), new PeriodPart(2, 3), PeriodPart.Range(3, 4, 4), PeriodPart.Range(3, 120, 160) })
        {
            Assert.That(PeriodPart.Parse(part.ToString()), Is.EqualTo(part), part.ToString());
        }

        Assert.That(PeriodPart.Parse("2/3"), Is.EqualTo(new PeriodPart(2, 3)));
        Assert.That(PeriodPart.Range(2, 4, 8), Is.EqualTo(PeriodPart.Range(1, 2, 4)), "kept reduced");
        Assert.That(PeriodPart.Range(3, 4, 4).Scale(10), Is.EqualTo(3), "a quarter needs a quarter of the cycles, rounded up");
        Assert.That(() => PeriodPart.Range(3, 3, 4), Throws.InstanceOf<ArgumentOutOfRangeException>());
    }

    [Test]
    public void StaggeredStarts_StartLaterAndEndWithTheOptimizationPart()
    {
        var plan = WalkForwardPlan.For(new RobustnessSettings { StaggeredStarts = 5 });
        var count = 43_200;
        var mainEnd = plan.Main.Indices(count).To;
        var starts = plan.Starts.Select(s => s.Indices(count)).ToList();

        Assert.That(starts.Select(s => s.From), Is.EqualTo(new[] { 810, 1_620, 2_430, 3_240, 4_050 }), "k/40 of 32 400 candles");
        Assert.That(starts.All(s => s.To == mainEnd), Is.True);
    }

    // ================================================================ stability

    [Test]
    public void StabilityScore_OnConstructedNeighbors()
    {
        Assert.That(RobustScore.Stable(20m, []), Is.EqualTo(20m), "no neighbours: own score");
        Assert.That(RobustScore.Stable(20m, [20m, 25m]), Is.EqualTo(20m), "a plateau keeps it, a better neighbour never lifts it");
        Assert.That(RobustScore.Stable(20m, [10m, 30m]), Is.EqualTo(17.5m), "½·20 + ½·(10 + 20)/2");
        Assert.That(RobustScore.Stable(20m, [null]), Is.EqualTo(-0.5m), "an excluded neighbour counts −|20| − 1");
        Assert.That(RobustScore.Stable(0m, [null, null]), Is.EqualTo(-0.5m), "also below a zero score");
        Assert.That(RobustScore.Stable(-10m, [-5m, -30m]), Is.EqualTo(-15m), "½·(−10) + ½·(−10 − 30)/2");

        // A peak between bad neighbours falls behind a plateau with a lower own score.
        var peak = RobustScore.Stable(30m, [5m, 0m, null, 10m]);
        var plateau = RobustScore.Stable(22m, [21m, 22m, 23m, 20m]);
        Assert.That(plateau, Is.GreaterThan(peak));
    }

    // ================================================================ finalist checks

    private static CandidateEvaluation Evaluation(int id, PeriodPart part, OptimizationStage stage, decimal? score, string? reason = null, bool liquidated = false,
        int day = 0)
    {
        var from = BacktestData.T0.AddDays(day);
        var metrics = new BacktestMetrics { From = from, To = from.AddDays(1), Liquidated = liquidated, AveragingDepthHistogram = [0] };
        return new CandidateEvaluation(id, new ParameterVector([id]), part, stage, DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"), $"hash{id}", $"key{id}",
            score != null ? CandidateStatus.Evaluated : CandidateStatus.Excluded, metrics, score, reason, []) { From = from, To = from.AddDays(1) };
    }

    private static IReadOnlyList<CandidateEvaluation> Sections(params decimal?[] scores)
        => scores.Select((s, k) => Evaluation(100 + k, PeriodPart.Range(k, k + 1, scores.Length),
            k == scores.Length - 1 ? OptimizationStage.Test : OptimizationStage.WalkForward, s, s == null ? "liquidiert" : null, liquidated: s == null)).ToList();

    [Test]
    public void AFinalist_PassingAllChecks_IsRankedByItsTestValue()
    {
        var main = Evaluation(1, new PeriodPart(3, 4), OptimizationStage.Refinement, 40m);
        var sections = Sections(15m, -3m, 12m, 9m);
        IReadOnlyList<CandidateEvaluation> starts = [Evaluation(2, PeriodPart.Range(3, 120, 160), OptimizationStage.StaggeredStart, 35m, day: 7),
            Evaluation(3, PeriodPart.Range(3, 60, 80), OptimizationStage.StaggeredStart, 44m, day: 14)];
        IReadOnlyList<CandidateEvaluation> neighbors = [Evaluation(4, new PeriodPart(3, 4), OptimizationStage.Neighbor, 30m),
            Evaluation(5, new PeriodPart(3, 4), OptimizationStage.Neighbor, null, "liquidiert", liquidated: true)];

        var finalist = CandidateRobustness.Create(main, sections, sections[^1], starts, neighbors, walkForward: true);

        Assert.That(finalist.ExclusionReason, Is.Null, "a section with a loss is no reason - only a liquidation");
        Assert.That(finalist.WorstStartScore, Is.EqualTo(35m), "the worst of 40, 35 and 44");
        Assert.That(finalist.NeighborScore, Is.EqualTo((30m + -36m) / 2), "min(30, 35) and −|35| − 1");
        Assert.That(finalist.OptimizationScore, Is.EqualTo(35m / 2 + (30m - 36m) / 4));
        Assert.That(finalist.TestScore, Is.EqualTo(9m));
        Assert.That(finalist.FinalScore, Is.EqualTo(9m), "walk-forward: the ranking sorts by the test value");

        var without = CandidateRobustness.Create(main, [], null, starts, neighbors, walkForward: false);
        Assert.That(without.FinalScore, Is.EqualTo(without.OptimizationScore), "without walk-forward by the optimization value");
    }

    [Test]
    public void ALiquidation_InAnySectionStartOrTheTest_ExcludesTheFinalist()
    {
        var main = Evaluation(1, new PeriodPart(3, 4), OptimizationStage.Refinement, 40m);
        IReadOnlyList<CandidateEvaluation> starts = [Evaluation(2, PeriodPart.Range(3, 120, 160), OptimizationStage.StaggeredStart, 35m, day: 7)];

        var section = CandidateRobustness.Create(main, Sections(15m, null, 12m, 9m), Sections(15m, null, 12m, 9m)[^1], starts, [], true);
        Assert.That(section.ExclusionReason, Is.EqualTo("Abschnitt 2: liquidiert"));
        Assert.That(section.FinalScore, Is.Null);

        var start = CandidateRobustness.Create(main, Sections(15m, 1m, 12m, 9m), Sections(15m, 1m, 12m, 9m)[^1],
            [Evaluation(2, PeriodPart.Range(3, 120, 160), OptimizationStage.StaggeredStart, null, "liquidiert", liquidated: true, day: 7)], [], true);
        Assert.That(start.ExclusionReason, Is.EqualTo("Start 08.01.2026: liquidiert"));

        var test = Sections(15m, 1m, 12m, null);
        Assert.That(CandidateRobustness.Create(main, test, test[^1], starts, [], true).ExclusionReason, Is.EqualTo("Abschnitt 4: liquidiert"));

        var fewCycles = Sections(15m, 1m, 12m, 9m).ToList();
        fewCycles[^1] = Evaluation(103, PeriodPart.Range(3, 4, 4), OptimizationStage.Test, null, "weniger als 3 Zyklen");
        Assert.That(CandidateRobustness.Create(main, fewCycles, fewCycles[^1], starts, [], true).ExclusionReason, Is.EqualTo("Prüfabschnitt: weniger als 3 Zyklen"),
            "the test section counts the job's limits");

        var shortSection = Sections(15m, 1m, 12m, 9m).ToList();
        shortSection[1] = Evaluation(101, PeriodPart.Range(1, 2, 4), OptimizationStage.WalkForward, null, "weniger als 3 Zyklen");
        Assert.That(CandidateRobustness.Create(main, shortSection, shortSection[^1], starts, [], true).ExclusionReason, Is.Null,
            "a single training section only counts for a liquidation");

        var ordered = CandidateRobustness.Order([section, CandidateRobustness.Create(main, Sections(15m, 1m, 12m, 9m), Sections(15m, 1m, 12m, 9m)[^1], starts, [], true)]);
        Assert.That(ordered.Select(f => f.IsRanked), Is.EqualTo(new[] { true, false }), "excluded finalists come last");
    }

    // ================================================================ runner

    [Test]
    public void TheTestSection_NeverFlowsIntoTheSearch()
    {
        // Two series with the same first three quarters; in the second, the last quarter crashes by 40 %.
        var calm = BacktestData.Synthetic(8);
        var boundary = WalkForwardPlan.For(new RobustnessSettings()).Test!.Value.Indices(calm.Count).From;
        var crashed = CandleSeries.Create(Enumerable.Range(0, calm.Count).Select(i =>
        {
            var c = calm[i];
            var f = i < boundary ? 1m : 1m - 0.4m * (i - boundary) / (calm.Count - boundary);
            return new Candle(c.OpenTime, c.Open * f, c.High * f, c.Low * f, c.Close * f, c.Volume);
        }).ToList(), calm.Interval);

        var a = OptimizationRunner.Run(Job(calm));
        var b = OptimizationRunner.Run(Job(crashed));
        var testStart = calm.OpenTime(boundary);

        bool Search(CandidateEvaluation e) => e.Stage is OptimizationStage.Screening or OptimizationStage.Narrowing or OptimizationStage.Final or OptimizationStage.Refinement;
        Assert.That(a.Evaluations.Where(Search).All(e => e.To <= testStart), Is.True, "no search evaluation reaches into the test section");
        Assert.That(Trace(b.Evaluations.Where(Search)), Is.EqualTo(Trace(a.Evaluations.Where(Search))), "same search whatever the test section holds");
        // The first wave of finalists is the search's best (distinct) results - the same; who replaces a finalist that fails
        // in the test section may differ, that is what the test section is for.
        var firstWave = a.Evaluations.Where(e => Search(e) && e.Status == CandidateStatus.Evaluated && e.Part == new PeriodPart(3, 4))
            .OrderByDescending(e => e.Score).ThenBy(e => e.Id).DistinctBy(e => BacktestResultSerializer.SerializeMetrics(e.Metrics!)).Take(4).Select(e => e.Id).ToList();
        Assert.That(a.Finalists.Select(f => f.Main.Id), Is.SupersetOf(firstWave));
        Assert.That(b.Finalists.Select(f => f.Main.Id), Is.SupersetOf(firstWave), "the same first finalists");
        Assert.That(Trace(b.Evaluations.Where(e => e.Stage == OptimizationStage.Test)), Is.Not.EqualTo(Trace(a.Evaluations.Where(e => e.Stage == OptimizationStage.Test))),
            "only their test values differ");
    }

    [Test]
    public void Robustness_RanksTheFinalists_SameWithOneOrEightThreads()
    {
        var phases = new List<OptimizationPhase>();
        var one = OptimizationRunner.Run(Job(threads: 1), new SyncProgress(p => phases.Add(p.Phase)));
        var eight = OptimizationRunner.Run(Job(threads: 8));

        Assert.That(Trace(eight.Evaluations), Is.EqualTo(Trace(one.Evaluations)), "the checks are deterministic, staggered starts included");
        Assert.That(eight.Ranking.Select(e => e.Id), Is.EqualTo(one.Ranking.Select(e => e.Id)));
        Assert.That(phases, Does.Contain(OptimizationPhase.Robustness));
        Assert.That(one.Runs, Is.GreaterThan(48), "the checks run on top of the budget");

        var main = new PeriodPart(3, 4);
        var ranked = one.Finalists.Count(f => f.IsRanked);
        Assert.That(ranked, Is.InRange(1, 4), "four should pass");
        Assert.That(one.Finalists, Has.Count.LessThanOrEqualTo(50));
        Assert.That(one.Finalists.Count, Is.EqualTo(ranked).Or.GreaterThan(ranked), "an excluded finalist was replaced by the next result");
        Assert.That(one.Ranking, Is.EqualTo(one.Finalists.Where(f => f.IsRanked).Select(f => f.Main)));
        Assert.That(one.Finalists.Where(f => f.IsRanked).Select(f => f.FinalScore), Is.Ordered.Descending);
        Assert.That(one.Finalists.Select(f => f.Main.Id).Distinct().Count(), Is.EqualTo(one.Finalists.Count));
        foreach (var finalist in one.Finalists)
        {
            Assert.That(finalist.Main.Part, Is.EqualTo(main));
            Assert.That(finalist.Sections.Select(s => s.Part.ToString()), Is.EqualTo(new[] { "1/4", "1-2/4", "2-3/4", "3-4/4" }));
            Assert.That(finalist.Starts, Has.Count.EqualTo(3));
            Assert.That(finalist.Neighbors.All(n => n.Part == main && n.ConfigHash != finalist.Main.ConfigHash), Is.True);
            Assert.That(finalist.Neighbors.Select(n => n.ConfigHash).Distinct().Count(), Is.EqualTo(finalist.Neighbors.Count));
            if (finalist.IsRanked)
            {
                Assert.That(finalist.Neighbors, Is.Not.Empty);
                Assert.That(finalist.FinalScore, Is.EqualTo(finalist.TestScore));
                Assert.That(finalist.OptimizationScore, Is.LessThanOrEqualTo(finalist.WorstStartScore));
                Assert.That(finalist.WorstStartScore, Is.LessThanOrEqualTo(finalist.Main.Score));
            }
            else
            {
                Assert.That(finalist.Neighbors, Is.Empty, "no neighbours for one that already failed");
            }
        }

        Assert.That(one.Evaluations.Select(e => e.Stage).Distinct(), Is.SupersetOf(new[]
        {
            OptimizationStage.Screening, OptimizationStage.WalkForward, OptimizationStage.Test, OptimizationStage.StaggeredStart, OptimizationStage.Neighbor
        }));
        Assert.That(Job().ScoringVersion, Does.EndWith("/r1/wf4/f4of50/s3/n"));
    }

    [Test]
    public void WithoutRobustness_TheJobIsTheSearchAlone()
    {
        var result = OptimizationRunner.Run(Job() with { Robustness = null });

        Assert.That(result.Finalists, Is.Empty);
        Assert.That(result.Runs, Is.EqualTo(48));
        Assert.That(result.Ranking.All(e => e.Part.IsWhole), Is.True);
        Assert.That(Job() with { Robustness = null }, Has.Property(nameof(OptimizationJob.ScoringVersion)).EqualTo(new OptimizationObjective().Version));
    }

    [Test]
    public void TheEstimate_CountsTheChecksOnTop()
    {
        var plain = OptimizationEfforts.EstimateDuration(1000, 365, 16);
        var robust = OptimizationEfforts.EstimateDuration(1000, 365, 16, new RobustnessSettings());

        // 10 finalists · (1 + ¾ · (4 − 10/40) + 20 · ¾) = 188.125 runs over the year; the search on ¾ of it.
        Assert.That(OptimizationEfforts.RobustnessRunEquivalents(new RobustnessSettings()), Is.EqualTo(188.125).Within(1e-9));
        Assert.That(robust.Min.TotalSeconds, Is.EqualTo((OptimizationEfforts.FullRunEquivalents(1000) * 0.75 * 0.25 + 188.125) * 0.9).Within(1e-6));
        // At most 40 replaced finalists with their sections and starts: 40 · (1 + 2.8125) = 152.5.
        Assert.That(robust.Max.TotalSeconds, Is.EqualTo((OptimizationEfforts.FullRunEquivalents(1000) * 0.75 + 188.125 + 152.5) * 0.9).Within(1e-6));
        Assert.That(robust.Min, Is.GreaterThan(plain.Min), "the checks run their whole parts");
    }

    private sealed class SyncProgress(Action<OptimizationProgress> report) : IProgress<OptimizationProgress>
    {
        public void Report(OptimizationProgress value) => report(value);
    }
}
