using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Optimization;
using CryptoManager.Net.Bots.Parameters;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>Y4 / DCA-19: the dynamics blocks in the search space, and the static twin of dynamic finalists and the template.</summary>
public class StaticVsDynamicOptimizationTests
{
    private const decimal Price = 50_000m;
    private static readonly BacktestSettings Settings = new() { FundingMode = FundingMode.Off };

    private static DcaBotConfig Dynamic(DcaBotConfig config)
        => config with { Dynamics = new DynamicsSettings { ImpulseTrailing = new ImpulseTrailingSettings(), Reentry = new ReentrySettings() } };

    /// <summary>A reentry that comes back soon - enough cycles on the synthetic data for the job's limits.</summary>
    private static DcaBotConfig QuickDynamic(DcaBotConfig config)
        => config with
        {
            Dynamics = new DynamicsSettings
            {
                ImpulseTrailing = new ImpulseTrailingSettings(),
                Reentry = new ReentrySettings { PullbackPct = 0.5m, ReversalPct = 0.2m, MaxWaitMinutes = 60, OnTimeout = ReentryTimeout.Start }
            }
        };

    private static OptimizationJob Job(DcaBotConfig template, RobustnessSettings? robustness = null, int threads = 8, bool compare = true)
        => new()
        {
            Template = template,
            Candles = BacktestData.Synthetic(8),
            Rules = TestData.BtcRules(),
            Settings = Settings,
            Objective = new OptimizationObjective(limits: new OptimizationLimits { MinCycles = 3 }),
            Budget = 48,
            MaxDegreeOfParallelism = threads,
            Robustness = robustness,
            CompareTemplate = compare
        };

    /// <summary>The evaluations by run key (the run, not the stored configuration) - the same for a template whose blocks
    /// don't act and the plain static one.</summary>
    private static IEnumerable<string> RunTrace(OptimizationResult result)
        => result.Evaluations.Select(e => $"{e.Id} {e.Stage} {e.Part} {e.RunKey[..16]} {e.Status} {e.Score}");

    private static IEnumerable<string> Trace(OptimizationResult result)
        => result.Evaluations.Select(e => $"{e.Id} {e.Stage} {e.Part} {e.ConfigHash[..12]} {e.Status} {e.Score}");

    // ================================================================ search space

    [Test]
    public void ActiveBlocks_AddOnOffAndTheirNumbers_AfterTheCatalogsDimensions()
    {
        var space = ParameterSpace.Create(Dynamic(TestData.Tv1()), Price, TestData.BtcRules());

        Assert.That(space.Dimensions.Take(ParameterSpace.SearchDimensions.Count), Is.EqualTo(ParameterSpace.SearchDimensions));
        Assert.That(space.Dimensions.Skip(ParameterSpace.SearchDimensions.Count).Select(d => d.Path), Is.EqualTo(new[]
        {
            "dynamics.impulseTrailing.enabled", "dynamics.impulseTrailing.windowMinutes", "dynamics.impulseTrailing.risePct", "dynamics.impulseTrailing.deviationPct",
            "dynamics.reentry.enabled", "dynamics.reentry.pullbackPct", "dynamics.reentry.reversalPct", "dynamics.reentry.maxWaitMinutes"
        }));
        Assert.That(space.Dimensions[space.IndexOf("dynamics.impulseTrailing.windowMinutes")].Values, Is.EqualTo(new object[] { 5m, 15m, 30m, 60m }));
        Assert.That(space.Dimensions[space.IndexOf("dynamics.reentry.maxWaitMinutes")].Values, Is.EqualTo(new object[] { 0m, 60m, 360m, 1440m }));
        Assert.That(space.Dimensions[space.IndexOf("dynamics.impulseTrailing.risePct")].Values.Cast<decimal>(), Is.All.GreaterThan(0.5m),
            "only rises above \"Impuls vorbei unter\" (0.5 %) are valid");
        Assert.That(ParameterSpace.DimensionsOf(Dynamic(TestData.Tv1())).Select(d => d.Path), Is.EqualTo(space.Dimensions.Select(d => d.Path)));
    }

    [Test]
    public void BlocksThatDontAct_AreNotSearched()
    {
        var both = Dynamic(TestData.Tv1());
        var mainSwitchOff = DcaDynamics.ToStatic(both);
        var blockOff = both with { Dynamics = both.Dynamics! with { Reentry = both.Dynamics.Reentry! with { Enabled = false } } };

        Assert.That(ParameterSpace.DimensionsOf(mainSwitchOff), Is.EqualTo(ParameterSpace.SearchDimensions));
        Assert.That(ParameterSpace.DimensionsOf(TestData.Tv1()), Is.EqualTo(ParameterSpace.SearchDimensions));
        Assert.That(ParameterSpace.DimensionsOf(blockOff).Select(d => d.Path).Where(p => p.StartsWith("dynamics.", StringComparison.Ordinal)),
            Is.All.StartsWith("dynamics.impulseTrailing."));
    }

    [Test]
    public void AConditionInsteadOfTheNumbers_KeepsThemOutOfTheSearch()
    {
        var rsi = new Gates.IndicatorThresholdSpec(Features.FeatureDefinition.Parse("rsi(14)@15m"), Gates.ComparisonOperator.GreaterThan, 70m).ToDefinition();
        var template = Dynamic(TestData.Tv1());
        template = template with
        {
            Dynamics = template.Dynamics! with
            {
                ImpulseTrailing = template.Dynamics.ImpulseTrailing! with { Condition = rsi },
                Reentry = template.Dynamics.Reentry! with { ReversalCondition = rsi }
            }
        };

        Assert.That(ParameterSpace.DimensionsOf(template).Select(d => d.Path).Where(p => p.StartsWith("dynamics.", StringComparison.Ordinal)), Is.EqualTo(new[]
        {
            "dynamics.impulseTrailing.enabled", "dynamics.impulseTrailing.deviationPct", "dynamics.reentry.enabled", "dynamics.reentry.pullbackPct",
            "dynamics.reentry.maxWaitMinutes"
        }));
    }

    [Test]
    public void TheDynamicTemplate_IsAPointOfTheSpace()
    {
        var template = Dynamic(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"));
        var space = ParameterSpace.Create(template, Price, TestData.BtcRules());

        Assert.That(DcaConfigSchema.ComputeHash(space.ToConfig(space.Default)), Is.EqualTo(DcaConfigSchema.ComputeHash(template)));
    }

    [Test]
    public void ASwitchedOffBlock_KeepsTheTemplatesNumbers_SoTheyHaveNoEffect()
    {
        var space = ParameterSpace.Create(Dynamic(TestData.Tv1()), Price, TestData.BtcRules());
        var off = space.Default.With(space.IndexOf("dynamics.reentry.enabled"), 0);

        var a = space.ToConfig(off.With(space.IndexOf("dynamics.reentry.pullbackPct"), 0));
        var b = space.ToConfig(off.With(space.IndexOf("dynamics.reentry.pullbackPct"), 15));
        Assert.That(DcaConfigSchema.ComputeHash(a), Is.EqualTo(DcaConfigSchema.ComputeHash(b)));
        Assert.That(a.Dynamics!.Reentry, Is.EqualTo(space.Template.Dynamics!.Reentry! with { Enabled = false }));
        Assert.That(DcaDynamics.ActiveKeys(a), Is.EqualTo(DcaDynamics.ImpulseTrailingKey));

        var none = off.With(space.IndexOf("dynamics.impulseTrailing.enabled"), 0);
        Assert.That(DcaDynamics.IsDynamic(space.ToConfig(none)), Is.False, "both off - a static candidate");
        Assert.That(DcaDynamics.Variant(space.ToConfig(none)), Is.EqualTo(DcaDynamics.StaticVariant));
    }

    [Test]
    public void WithoutImpulseTrailing_TheTrailingTakeProfitIsPossibleAgain()
    {
        var space = ParameterSpace.Create(Dynamic(TestData.Tv1()), Price, TestData.BtcRules());
        var trailing = space.Default.With(space.IndexOf("takeProfit.mode"), 1);

        Assert.That(space.ToConfig(trailing).TakeProfit.Mode, Is.EqualTo(TakeProfitMode.Regular), "with the block on it stays regular (V01)");
        var off = trailing.With(space.IndexOf("dynamics.impulseTrailing.enabled"), 0);
        Assert.That(space.ToConfig(off).TakeProfit.Mode, Is.EqualTo(TakeProfitMode.Trailing));
        Assert.That(space.Validate(off).Issues.Where(i => i.Severity == ValidationSeverity.Error), Is.Empty);
    }

    [Test]
    public void TheReversal_StaysBelowThePullback()
    {
        var space = ParameterSpace.Create(Dynamic(TestData.Tv1()), Price, TestData.BtcRules());
        var pullback = space.IndexOf("dynamics.reentry.pullbackPct");
        var reversal = space.IndexOf("dynamics.reentry.reversalPct");
        var vector = space.Default.With(pullback, 0).With(reversal, space.Dimensions[reversal].Count - 1); // 0.5 % pullback, 3 % reversal

        var config = space.ToConfig(vector);
        Assert.That(config.Dynamics!.Reentry!.ReversalPct, Is.LessThan(config.Dynamics.Reentry.PullbackPct));
        Assert.That(space.Validate(vector).Issues.Where(i => i.Severity == ValidationSeverity.Error), Is.Empty);
    }

    [Test]
    public void Changes_NameTheBlocks()
    {
        var template = Dynamic(TestData.Tv1());
        var changes = ParameterSpace.Changes(template, DcaDynamics.ToStatic(template));

        Assert.That(changes.Select(c => c.Dimension.Path), Does.Contain("dynamics.impulseTrailing.enabled").And.Contain("dynamics.reentry.enabled"));
        Assert.That(changes.Single(c => c.Dimension.Path == "dynamics.impulseTrailing.enabled").To, Is.EqualTo(false));
        Assert.That(ParameterSpace.Changes(TestData.Tv1(), TestData.Tv1()), Is.Empty);
        Assert.That(ParameterSpace.Changes(TestData.Tv1(), DcaDynamics.ToStatic(template)), Is.Empty, "a switched-off dynamics does nothing");
    }

    // ================================================================ runner

    [Test]
    public void ATemplateWithoutActingBlocks_SearchesExactlyAsAStaticOne()
    {
        var plain = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT");
        var robustness = new RobustnessSettings { Finalists = 2, StaggeredStarts = 2 };
        var staticRun = OptimizationRunner.Run(Job(plain, robustness));
        var switchedOff = OptimizationRunner.Run(Job(DcaDynamics.ToStatic(Dynamic(plain)), robustness));

        Assert.That(switchedOff.Space.Dimensions, Is.EqualTo(staticRun.Space.Dimensions));
        Assert.That(RunTrace(switchedOff), Is.EqualTo(RunTrace(staticRun)));
        Assert.That(switchedOff.Evaluations.Any(e => e.Stage == OptimizationStage.StaticTwin), Is.False);
        Assert.That(switchedOff.TemplateTwin, Is.Null);
        Assert.That(staticRun.Finalists.All(f => f.Twin == null), Is.True);
    }

    [Test]
    public void TheTwin_IsToStatic_OnTheSamePartsAsTheFinalistsChecks()
    {
        var template = QuickDynamic(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"));
        // No search: the template is the only candidate and becomes the finalist.
        var job = Job(template, new RobustnessSettings { Finalists = 1, StaggeredStarts = 2 }) with
        {
            StrategyFactory = _ => new NoSearch(),
            Objective = new OptimizationObjective(limits: new OptimizationLimits { MinCycles = 1 })
        };
        var result = OptimizationRunner.Run(job);

        Assume.That(result.Template!.Status, Is.EqualTo(CandidateStatus.Evaluated), "the default template trades on the synthetic data");
        var finalist = result.Finalists.Single();
        Assume.That(finalist.IsRanked, Is.True);
        var twin = finalist.Twin;
        Assert.That(twin, Is.Not.Null);
        var staticHash = DcaDynamics.RunHash(DcaDynamics.ToStatic(template));
        foreach (var evaluation in twin!.Sections.Concat(twin.Starts).Prepend(twin.Main))
        {
            Assert.That(DcaDynamics.RunHash(evaluation.Config), Is.EqualTo(staticHash));
            Assert.That(DcaDynamics.IsDynamic(evaluation.Config), Is.False);
        }

        Assert.That(twin.Main.Part, Is.EqualTo(finalist.Main.Part));
        Assert.That(twin.Sections.Select(e => e.Part), Is.EqualTo(finalist.Sections.Select(e => e.Part)));
        Assert.That(twin.Test!.Part, Is.EqualTo(finalist.Test!.Part));
        Assert.That(twin.Starts.Select(e => e.Part), Is.EqualTo(finalist.Starts.Select(e => e.Part)));
        Assert.That(finalist.Neighbors.All(n => n.Stage != OptimizationStage.StaticTwin), Is.True, "no neighbours for the twin");

        var summary = FinalistSummary.Of(finalist).Twin!;
        Assert.That(summary.Value, Is.EqualTo(twin.Test.Score));
        Assert.That(summary.NetProfitPct, Is.EqualTo(twin.Test.Metrics!.NetProfitPct));

        // The template's own twin: its parts (optimization part and test section) - here the same runs, from the cache.
        Assert.That(result.TemplateTwin, Is.Not.Null);
        Assert.That(result.TemplateTwin!.Main.Part, Is.EqualTo(result.Template.Part));
        Assert.That(result.TemplateTwin.Test!.Part, Is.EqualTo(result.TemplateTest!.Part));
        Assert.That(result.TemplateTwin.Main, Is.SameAs(twin.Main));
        Assert.That(result.Evaluations.Where(e => e.Stage == OptimizationStage.StaticTwin), Is.Not.Empty);
    }

    [Test]
    public void TheTwins_RunOutsideTheBudget()
    {
        var template = Dynamic(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"));
        var result = OptimizationRunner.Run(Job(template, compare: false));

        Assert.That(result.Runs, Is.EqualTo(48), "the search's budget, no twins without finalists or comparison");
        Assert.That(result.Evaluations.Any(e => e.Stage == OptimizationStage.StaticTwin), Is.False);
        Assert.That(result.Evaluations.Select(e => DcaDynamics.Variant(e.Config)).Distinct(), Is.EquivalentTo(new[] { "static", "dynamic" }),
            "the search finds static and dynamic candidates");
    }

    [Test]
    public void SameResult_WithOneOrEightThreads()
    {
        var template = QuickDynamic(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"));
        var robustness = new RobustnessSettings { Finalists = 3, StaggeredStarts = 2 };
        var one = OptimizationRunner.Run(Job(template, robustness, threads: 1));
        var eight = OptimizationRunner.Run(Job(template, robustness, threads: 8));

        Assert.That(one.TemplateTwin, Is.Not.Null);
        Assert.That(Trace(eight), Is.EqualTo(Trace(one)));
        Assert.That(eight.Finalists.Select(f => f.Twin?.Summary), Is.EqualTo(one.Finalists.Select(f => f.Twin?.Summary)));
        Assert.That(eight.TemplateTwin?.Summary, Is.EqualTo(one.TemplateTwin?.Summary));
    }

    [Test]
    public void TheExport_NamesVariantDynamicsAndTwin()
    {
        var names = OptimizationExport.Columns.Select(c => c.Name).ToList();

        Assert.That(OptimizationExport.FormatVersion, Is.EqualTo("optimization-export-3"));
        Assert.That(names, Does.Contain("cand.variant").And.Contain("cand.dynamics").And.Contain("cand.twin.value").And.Contain("p.dynamics.reentry.pullbackPct"));
        var variant = OptimizationExport.Columns.Single(c => c.Name == "cand.variant");
        var dynamics = OptimizationExport.Columns.Single(c => c.Name == "cand.dynamics");
        var row = new OptimizationExportRow
        {
            Job = null!,
            EvaluationId = 1,
            Stage = OptimizationStage.StaticTwin,
            Part = PeriodPart.Whole,
            From = BacktestData.T0,
            To = BacktestData.T0,
            Status = CandidateStatus.Evaluated,
            ConfigHash = "x",
            Config = Dynamic(TestData.Tv1()),
            RunKey = "k"
        };
        Assert.That(variant.Value(row), Is.EqualTo("dynamic"));
        Assert.That(dynamics.Value(row), Is.EqualTo("impulseTrailing reentry"));
        Assert.That(variant.Value(row with { Config = TestData.Tv1() }), Is.EqualTo("static"));
    }

    [Test]
    public void TheCatalogsDynamicsRanges_LieInsideTheCheckBounds_OnTheInputGrid()
    {
        foreach (var descriptor in DcaParameterCatalog.Dynamics.Where(d => d.Search != null))
        {
            var range = descriptor.Search!;
            Assert.That(range.Min, Is.GreaterThanOrEqualTo(descriptor.Min!.Value), descriptor.Path);
            Assert.That(range.Max, Is.LessThanOrEqualTo(descriptor.Max!.Value), descriptor.Path);
            Assert.That((range.Max - range.Min) % range.Step, Is.EqualTo(0m), descriptor.Path);
            Assert.That(range.Step % descriptor.Step!.Value, Is.EqualTo(0m), descriptor.Path);
        }

        Assert.That(DcaParameterCatalog.ImpulseWindowChoices.All(m => m >= 1 && m <= 240), Is.True);
        Assert.That(DcaParameterCatalog.ReentryMaxWaitChoices.Where(m => m > 0).All(m => m <= 43200), Is.True);
    }

    private sealed class NoSearch : IOptimizationStrategy
    {
        public IReadOnlyList<CandidateRequest> Propose(int maxCount) => [];

        public void Report(IReadOnlyList<CandidateEvaluation> evaluations)
        {
        }
    }
}
