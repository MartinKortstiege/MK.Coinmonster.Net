using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Optimization;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>"Ihre Einstellung": the optimizer also evaluates the template itself (<see cref="OptimizationJob.CompareTemplate"/>).</summary>
public class TemplateComparisonTests
{
    private static readonly BacktestSettings Settings = new() { FundingMode = FundingMode.Off };

    /// <summary>A take profit of 1.23 % lies between the search grid's 0.05 % steps - the template is no grid point.</summary>
    private static DcaBotConfig OffGridTemplate()
    {
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT");
        return config with { TakeProfit = config.TakeProfit with { Pct = 1.23m } };
    }

    private static OptimizationJob Job(DcaBotConfig template, RobustnessSettings? robustness, bool compare = true)
        => new()
        {
            Template = template,
            Candles = BacktestData.Synthetic(8),
            Rules = TestData.BtcRules(),
            Settings = Settings,
            Objective = new OptimizationObjective(limits: new OptimizationLimits { MinCycles = 3 }),
            Budget = 48,
            MaxDegreeOfParallelism = 8,
            Robustness = robustness,
            CompareTemplate = compare
        };

    /// <summary>The search's evaluations without their ids - the template's come first and shift them.</summary>
    private static IEnumerable<string> SearchTrace(OptimizationResult result)
        => result.Evaluations.Where(e => e.Stage != OptimizationStage.Template).Select(e => $"{e.Stage} {e.Part} {e.ConfigHash[..12]} {e.Status} {e.Score}");

    [Test]
    public void TheTemplate_RunsExactly_BeforeTheSearch_AndOutsideItsBudget()
    {
        var template = OffGridTemplate();
        var compared = OptimizationRunner.Run(Job(template, robustness: null));
        var plain = OptimizationRunner.Run(Job(template, robustness: null, compare: false));

        Assert.That(compared.Template, Is.Not.Null);
        Assert.That(compared.Template!.Id, Is.Zero, "first, so a cancelled job has it too");
        Assert.That(compared.Template.Stage, Is.EqualTo(OptimizationStage.Template));
        Assert.That(compared.Template.ConfigHash, Is.EqualTo(DcaConfigSchema.ComputeHash(template)), "exactly the panel's configuration");
        Assert.That(compared.Template.Config.TakeProfit.Pct, Is.EqualTo(1.23m));
        Assert.That(compared.Template.Part.IsWhole, Is.True);
        Assert.That(compared.TemplateTest, Is.Null, "no test section without walk-forward");

        Assert.That(compared.Runs, Is.EqualTo(plain.Runs + 1), "the search keeps its whole budget");
        Assert.That(SearchTrace(compared), Is.EqualTo(SearchTrace(plain)), "the strategy never learns from it");
        Assert.That(plain.Template, Is.Null);
        Assert.That(plain.Evaluations.Any(e => e.Stage == OptimizationStage.Template), Is.False);
    }

    [Test]
    public void WithWalkForward_TheTemplateAlsoRunsOnTheTestSection()
    {
        var template = OffGridTemplate();
        var result = OptimizationRunner.Run(Job(template, new RobustnessSettings { Finalists = 2, StaggeredStarts = 2 }));

        Assert.That(result.Template!.Part, Is.EqualTo(new PeriodPart(3, 4)), "on the optimization part, like the candidates");
        Assert.That(result.TemplateTest, Is.Not.Null);
        Assert.That(result.TemplateTest!.Stage, Is.EqualTo(OptimizationStage.Template));
        Assert.That(result.TemplateTest.Part, Is.EqualTo(result.Plan.Test));
        Assert.That(result.TemplateTest.ConfigHash, Is.EqualTo(result.Template.ConfigHash));
        Assert.That(result.Evaluations.Take(2), Is.EqualTo(new[] { result.Template, result.TemplateTest }));
    }

    [Test]
    public void TheTemplateAsFinalist_IsCheckedWithItsOwnConfiguration_NotItsGridPoint()
    {
        var template = OffGridTemplate();
        // A search that proposes nothing: the template is the only candidate, so it becomes the finalist.
        var job = Job(template, new RobustnessSettings { Finalists = 1, StaggeredStarts = 2 }) with { StrategyFactory = _ => new NoSearch() };
        var result = OptimizationRunner.Run(job);

        Assume.That(result.Template!.Status, Is.EqualTo(CandidateStatus.Evaluated), "the default template trades on the synthetic data");
        var finalist = result.Finalists.Single();
        Assert.That(finalist.Main, Is.SameAs(result.Template));
        var checks = finalist.Sections.Concat(finalist.Starts).ToList();
        Assert.That(checks, Is.Not.Empty);
        Assert.That(checks.All(e => e.ConfigHash == result.Template.ConfigHash), Is.True, "sections and starts run the exact template");
        Assert.That(finalist.Test, Is.SameAs(result.TemplateTest), "its test section run is the comparison's (same run key, from the cache)");
        Assert.That(finalist.Neighbors.All(n => n.ConfigHash != result.Template.ConfigHash), Is.True);
    }

    [Test]
    public void AnInvalidTemplate_IsReported_WithoutARun()
    {
        var template = OffGridTemplate() with { Leverage = 1000m };
        var result = OptimizationRunner.Run(Job(template, robustness: null));

        Assert.That(result.Template!.Status, Is.EqualTo(CandidateStatus.Invalid));
        Assert.That(result.Template.ExclusionReason, Is.Not.Empty);
        Assert.That(result.Template.Metrics, Is.Null);
        Assert.That(result.Ranking, Does.Not.Contain(result.Template));
    }

    private sealed class NoSearch : IOptimizationStrategy
    {
        public IReadOnlyList<CandidateRequest> Propose(int maxCount) => [];

        public void Report(IReadOnlyList<CandidateEvaluation> evaluations)
        {
        }
    }
}
