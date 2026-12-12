using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Tests;

public class DcaPresetFactoryTests
{
    [Test]
    public void ThreePresets_AreLoadedFromTheEmbeddedData()
    {
        Assert.That(DcaPresetFactory.Presets.Select(p => p.Key), Is.EqualTo(new[] { "ShortTerm", "MidTerm", "LongTerm" }));
        Assert.That(DcaPresetFactory.Presets.Select(p => p.DisplayName), Is.EqualTo(new[] { "Kurzfristig", "Mittelfristig", "Langfristig" }));
        Assert.Throws<ArgumentException>(() => DcaPresetFactory.Get("Unknown"));
    }

    [Test]
    public void Create_SplitsTheMarginAndDerivesTheStepFromTheCoverage()
    {
        var config = DcaPresetFactory.Create("MidTerm", 100m, 10m, MarginMode.Cross, TradeDirection.Long, "BTCUSDT", "Bybit");

        Assert.That(config.BaseOrder.Margin, Is.EqualTo(25m));
        Assert.That(config.Averaging.Margin, Is.EqualTo(75m));
        Assert.That(config.InitialMargin, Is.EqualTo(100m));
        Assert.That(config.Averaging.Count, Is.EqualTo(5));
        // 6 % / (1 + 1.2 + 1.44 + 1.728 + 2.0736) = 0.806... -> 0.81 (catalog input step 0.01)
        Assert.That(config.Averaging.StepPct, Is.EqualTo(0.81m));
        Assert.That(config.Averaging.StepMultiplier, Is.EqualTo(1.2m));
        Assert.That(config.Averaging.AmountMultiplier, Is.EqualTo(1.3m));
        Assert.That(config.Averaging.MaxActive, Is.EqualTo(5));
        Assert.That(config.TakeProfit.Pct, Is.EqualTo(1.2m));
        Assert.That(config.Leverage, Is.EqualTo(10m));
        Assert.That(config.MarginMode, Is.EqualTo(MarginMode.Cross));
        Assert.That(config.Symbol, Is.EqualTo("BTCUSDT"));
        Assert.That(config.StopLoss.Enabled, Is.False, "everything the preset doesn't define keeps its default");
    }

    [TestCase("ShortTerm")]
    [TestCase("MidTerm")]
    [TestCase("LongTerm")]
    public void Create_HitsThePresetCoverageWithinRounding(string key)
    {
        var preset = DcaPresetFactory.Get(key);
        var config = DcaPresetFactory.Create(key, 1000m, 3m, MarginMode.Isolated, TradeDirection.Long, "ETHUSDT", "Bybit");

        var coverage = DcaLadder.CoveragePct(config.Averaging.StepPct, config.Averaging.StepMultiplier, config.Averaging.Count);
        Assert.That(coverage, Is.EqualTo(preset.CoveragePct).Within(0.1m));
    }

    [TestCase("ShortTerm")]
    [TestCase("MidTerm")]
    [TestCase("LongTerm")]
    public void AllPresets_AreValidAtThreeTimesIsolated(string key)
    {
        var config = DcaPresetFactory.Create(key, 1000m, 3m, MarginMode.Isolated, TradeDirection.Long, "ETHUSDT", "Bybit");
        var evaluation = DcaConfigValidator.Evaluate(config, TestData.EthPrice, TestData.EthRules());

        Assert.That(evaluation.HasErrors, Is.False, string.Join(Environment.NewLine, evaluation.Issues.Select(i => $"{i.Code}: {i.Message}")));
    }

    [Test]
    public void LongTerm_AtTwentyTimesIsolated_ReportsV04WithLeverageFix_AndIsNotSilentlyCorrected()
    {
        var config = DcaPresetFactory.Create("LongTerm", 1000m, 20m, MarginMode.Isolated, TradeDirection.Long, "ETHUSDT", "Bybit");
        Assert.That(config.Leverage, Is.EqualTo(20m), "the factory never adjusts behind the user's back");

        var issue = DcaConfigValidator.Evaluate(config, TestData.EthPrice, TestData.EthRules()).Issues.Single(i => i.Code == "V04");
        Assert.That(issue.Severity, Is.EqualTo(ValidationSeverity.Error));

        var fixedConfig = issue.Fixes.Single().Apply(config);
        var fixedEvaluation = DcaConfigValidator.Evaluate(fixedConfig, TestData.EthPrice, TestData.EthRules());
        Assert.That(fixedEvaluation.Issues.Where(i => i.Code == "V04"), Is.Empty);
        Assert.That(fixedConfig.Leverage, Is.LessThan(20m));
    }
}
