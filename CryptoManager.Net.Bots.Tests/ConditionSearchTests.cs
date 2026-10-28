using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Gates;
using CryptoManager.Net.Bots.Optimization;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>I4 (PLAN_Bot-Optimierer.md §3): the template's indicator conditions as search dimensions - the structure
/// fixed, only on/off, interval, periods and threshold varied.</summary>
public class ConditionSearchTests
{
    private const decimal Price = 50_000m;
    private static readonly FeatureDefinition Rsi = FeatureDefinition.Parse("rsi(14)@1h");

    private static DcaBotConfig WithEntry(params IndicatorGateSpec[] specs)
        => DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with { EntryGates = specs.Select(s => s.ToDefinition()).ToList() };

    private static ParameterSpace Space(DcaBotConfig template) => ParameterSpace.Create(template, Price, TestData.BtcRules(), indicatorsAvailable: true);

    private static IEnumerable<ParameterVector> Vectors(ParameterSpace space, int count)
    {
        var random = new DeterministicRandom(11);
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
    public void AThresholdCondition_AddsOnOffIntervalPeriodAndValue_TheTemplateStaysAPoint()
    {
        var template = WithEntry(new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 33m));
        var space = Space(template);
        var slot = space.Conditions.Single();

        Assert.That(space.Dimensions, Has.Count.EqualTo(ParameterSpace.SearchDimensions.Count + 4));
        Assert.That(slot.Dimensions.Select(d => d.Path), Is.EqualTo(new[] { "entryGates[0].enabled", "entryGates[0].timeframe", "entryGates[0].periods", "entryGates[0].value" }));
        Assert.That(slot.Dimensions[1].Values, Is.EqualTo(new object[] { FeatureTimeframe.M15, FeatureTimeframe.H1, FeatureTimeframe.H4 }));
        Assert.That(slot.Dimensions[2].Values, Is.EqualTo(new object[] { "7", "14", "21", "28" }));
        Assert.That(slot.Dimensions[3].Values, Has.Count.EqualTo(18), "10–90 step 5, plus the template's 33");
        Assert.That(slot.Dimensions[3].Values, Does.Contain(33m));
        Assert.That(DcaConfigSchema.ComputeHash(space.ToConfig(space.Default)), Is.EqualTo(DcaConfigSchema.ComputeHash(template)), "the template is a point");

        Assert.That(ParameterSpace.FeatureUniverse(template).Select(f => f.Name), Is.EquivalentTo(
            new[] { "15m", "1h", "4h" }.SelectMany(tf => new[] { 7, 14, 21, 28 }.Select(p => $"rsi({p})@{tf}"))));
        Assert.That(ParameterSpace.DimensionsOf(template).Select(d => d.Path), Is.EqualTo(space.Dimensions.Select(d => d.Path)));
    }

    [Test]
    public void EveryCandidate_IsValid_UsesOnlyTheUniverse_AndRoundTrips()
    {
        var template = WithEntry(new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 35m),
            new IndicatorCrossSpec(FeatureDefinition.Parse("macd(12,26,9).line@1h"), Side.Above, FeatureDefinition.Parse("macd(12,26,9).signal@1h"), null, 2))
            with { Averaging = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT").Averaging with
            {
                Condition = new AveragingCondition { Mode = AveragingConditionMode.MarketAfterLevel, Gate = new PriceVsIndicatorSpec(FeatureDefinition.Parse("ema(50)@4h"), Side.Above).ToDefinition() }
            } };
        var space = Space(template);
        var universe = ParameterSpace.FeatureUniverse(template).ToHashSet();
        Assert.That(space.Conditions.Select(c => c.Path), Is.EqualTo(new[] { "entryGates[0]", "entryGates[1]", "averaging.condition" }));

        foreach (var vector in Vectors(space, 200))
        {
            var config = space.ToConfig(vector);
            var label = vector.ToString();
            Assert.That(space.Validate(vector).Issues.Where(i => i.Severity == ValidationSeverity.Error).Select(i => $"{i.Code} {i.Message}"), Is.Empty, label);
            Assert.That(IndicatorGates.RequiredFeatures(config).All(universe.Contains), Is.True, $"{label}: every feature is computed by the job");
            Assert.That(DcaConfigSchema.ComputeHash(space.ToConfig(space.FromConfig(config))), Is.EqualTo(DcaConfigSchema.ComputeHash(config)), label);
            if (config.Averaging.Condition is { } condition)
            {
                Assert.That(condition.Mode, Is.EqualTo(AveragingConditionMode.MarketAfterLevel), "the structure stays");
                Assert.That(IndicatorGates.TryParse(condition.Gate, out _), Is.InstanceOf<PriceVsIndicatorSpec>().With.Property("Position").EqualTo(Side.Above));
            }

            foreach (var spec in config.EntryGates.Select(g => IndicatorGates.TryParse(g, out _)!))
            {
                if (spec is IndicatorCrossSpec cross)
                {
                    Assert.That(cross.Other!.Periods, Is.EqualTo(cross.Feature.Periods), $"{label}: line and signal of the same MACD");
                    Assert.That(cross.Other.Timeframe, Is.EqualTo(cross.Feature.Timeframe));
                    Assert.That(cross.ValidCandles, Is.EqualTo(2));
                }
                else
                {
                    Assert.That(spec, Is.InstanceOf<IndicatorThresholdSpec>().With.Property("Operator").EqualTo(ComparisonOperator.LessThan));
                }
            }
        }
    }

    [Test]
    public void ASwitchedOffCondition_IsLeftOut_AndItsNumbersHaveNoEffect()
    {
        var template = WithEntry(new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 35m));
        var space = Space(template);
        var enabled = space.IndexOf("entryGates[0].enabled");
        var off = space.Default.With(enabled, 0);

        Assert.That(space.ToConfig(off).EntryGates, Is.Empty);
        Assert.That(space.ConfigHash(off.With(space.IndexOf("entryGates[0].periods"), 3).With(space.IndexOf("entryGates[0].value"), 0)),
            Is.EqualTo(space.ConfigHash(off)), "computed once");
        Assert.That(space.FromConfig(space.ToConfig(off)), Is.EqualTo(off));

        var other = space.Default.With(space.IndexOf("entryGates[0].timeframe"), 2).With(space.IndexOf("entryGates[0].periods"), 0);
        Assert.That(ParameterSpace.ConditionsText(space.ToConfig(other)), Is.EqualTo("Einstieg: rsi(7)@4h < 35"));
        var change = ParameterSpace.Changes(template, space.ToConfig(other)).Single();
        Assert.That((change.Dimension.Path, change.From, change.To), Is.EqualTo(("entryGates", (object)"rsi(14)@1h < 35", (object)"rsi(7)@4h < 35")));
    }

    [Test]
    public void ACrossOfTwoEmas_NeverMovesTheFirstOntoTheSecond()
    {
        var template = WithEntry(new IndicatorCrossSpec(FeatureDefinition.Parse("ema(50)@1h"), Side.Above, FeatureDefinition.Parse("ema(200)@1h"), null, 1));
        var slot = Space(template).Conditions.Single();

        Assert.That(slot.Dimensions.Single(d => d.Path.EndsWith(".periods", StringComparison.Ordinal)).Values, Is.EqualTo(new object[] { "20", "50", "100" }));
        Assert.That(slot.Dimensions.Any(d => d.Path.EndsWith(".value", StringComparison.Ordinal)), Is.False, "crossing a second indicator - no threshold");
    }

    [Test]
    public void WithoutIndicators_TheConditionsAreInvalid_AndTheRunnerAsksForTheFeatures()
    {
        var template = WithEntry(new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 35m));
        var space = ParameterSpace.Create(template, Price, TestData.BtcRules());
        Assert.That(space.Validate(space.Default).Issues.Select(i => i.Code), Does.Contain("V01"));

        var job = new OptimizationJob
        {
            Template = template,
            Candles = BacktestData.Synthetic(1),
            Rules = TestData.BtcRules(),
            Settings = new Backtesting.BacktestSettings { FundingMode = Backtesting.FundingMode.Off }
        };
        Assert.That(() => OptimizationRunner.Run(job), Throws.ArgumentException.With.Message.Contains("market context"));
        Assert.That(ParameterSpace.FeatureUniverse(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT")), Is.Empty);
    }
}
