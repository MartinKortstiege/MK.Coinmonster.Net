using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>P6: the configuration panel's arithmetic - slider, proportional margin split, clamping via the parameter
/// catalog, presets with undo, fixes.</summary>
public class DcaConfigEditorTests
{
    private static DcaEditorMarket BtcMarket => new(TestData.BtcPrice, TestData.BtcRules());

    private static DcaConfigEditor NewEditor(decimal? availableCapital = 1000m, DcaEditorMarket? market = null)
        => new(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"), market ?? BtcMarket, availableCapital);

    // ---------------------------------------------------------------- margin & slider

    [Test]
    public void SetInitialMargin_ScalesBaseAndAveragingProportionally()
    {
        var editor = NewEditor();

        editor.SetInitialMargin(200m);

        Assert.That(editor.Config.BaseOrder.Margin, Is.EqualTo(50m));
        Assert.That(editor.Config.Averaging.Margin, Is.EqualTo(150m));
        Assert.That(editor.InitialMargin, Is.EqualTo(200m));
    }

    [Test]
    public void SetInitialMargin_RoundsTheBaseToCents_AndTheAveragingTakesTheRest()
    {
        var editor = NewEditor();

        editor.SetInitialMargin(33.333m);

        // 33.333 -> 33.33; base 25 % = 8.3325 -> 8.33; averaging 25.00, sum exactly 33.33
        Assert.That(editor.InitialMargin, Is.EqualTo(33.33m));
        Assert.That(editor.Config.BaseOrder.Margin, Is.EqualTo(8.33m));
        Assert.That(editor.Config.Averaging.Margin, Is.EqualTo(25.00m));
    }

    [Test]
    public void SetInitialMargin_NeverGoesBelowTheBaseOrderMinimum()
    {
        var editor = NewEditor();

        editor.SetInitialMargin(0.2m);

        Assert.That(editor.Config.BaseOrder.Margin, Is.EqualTo(1m), "catalog minimum of baseOrder.margin");
        Assert.That(editor.Config.Averaging.Margin, Is.EqualTo(0m));
    }

    [Test]
    public void SetInitialMargin_FromZeroUsesTheDefaultSplit()
    {
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with
        {
            BaseOrder = new BaseOrderSettings { Margin = 0m },
            Averaging = new AveragingSettings { Margin = 0m }
        };
        var editor = new DcaConfigEditor(config, BtcMarket);

        editor.SetInitialMargin(100m);

        Assert.That(editor.Config.BaseOrder.Margin, Is.EqualTo(25m));
        Assert.That(editor.Config.Averaging.Margin, Is.EqualTo(75m));
    }

    [Test]
    public void MarginPercent_IsTheShareOfTheAvailableCapital()
    {
        var editor = NewEditor(availableCapital: 800m);

        Assert.That(editor.MarginPercent, Is.EqualTo(12.5m));
        Assert.That(editor.ExceedsAvailableCapital, Is.False);

        editor.SetInitialMargin(1000m);
        Assert.That(editor.MarginPercent, Is.EqualTo(125m));
        Assert.That(editor.ExceedsAvailableCapital, Is.True);
    }

    [Test]
    public void SetMarginPercent_RoundsDownToCents_AndSplitsProportionally()
    {
        var editor = NewEditor(availableCapital: 1234.56m);

        editor.SetMarginPercent(33.3m);

        // 1234.56 * 33.3 % = 411.10848 -> 411.10 (down); base 25 % = 102.775 -> 102.78; averaging 308.32
        Assert.That(editor.InitialMargin, Is.EqualTo(411.10m));
        Assert.That(editor.Config.BaseOrder.Margin, Is.EqualTo(102.78m));
        Assert.That(editor.Config.Averaging.Margin, Is.EqualTo(308.32m));
    }

    [Test]
    public void SetMarginPercent_At100_UsesExactlyTheAvailableCapital()
    {
        var editor = NewEditor(availableCapital: 21.89m);

        editor.SetMarginPercent(150m);

        Assert.That(editor.InitialMargin, Is.EqualTo(21.89m), "clamped to 100 %");
        Assert.That(editor.MarginPercent, Is.EqualTo(100m));
    }

    [Test]
    public void SetMarginPercent_WithoutCapital_Throws()
    {
        var editor = NewEditor(availableCapital: null);

        Assert.That(editor.MarginPercent, Is.Null);
        Assert.Throws<InvalidOperationException>(() => editor.SetMarginPercent(50m));
    }

    // ---------------------------------------------------------------- clamping

    [TestCase("averaging.stepPct", 0, 0.01)]
    [TestCase("averaging.stepPct", 1.234, 1.23)]
    [TestCase("averaging.stepMultiplier", 5, 3)]
    [TestCase("averaging.amountMultiplier", 0.5, 1)]
    [TestCase("leverage", 0.5, 1)]
    [TestCase("leverage", 500, 125)]
    [TestCase("takeProfit.pct", 1.005, 1.01)]
    [TestCase("averaging.count", 7.6, 8)]
    [TestCase("averaging.count", 60, 50)]
    [TestCase("averaging.count", -3, 0)]
    public void Clamp_UsesTheCatalogBoundsAndStep(string path, decimal input, decimal expected)
    {
        Assert.That(DcaConfigEditor.Clamp(path, input), Is.EqualTo(expected));
    }

    [Test]
    public void Clamp_RejectsNonNumericPaths()
    {
        Assert.Throws<ArgumentException>(() => DcaConfigEditor.Clamp("direction", 1m));
        Assert.Throws<ArgumentException>(() => DcaConfigEditor.Clamp("does.not.exist", 1m));
    }

    [Test]
    public void SetNumber_StoresTheClampedValue_AndReEvaluates()
    {
        var editor = NewEditor();
        var revision = editor.Revision;

        editor.SetNumber("averaging.stepPct", 0m);
        editor.SetNumber("averaging.count", 3m);

        Assert.That(editor.Config.Averaging.StepPct, Is.EqualTo(0.01m));
        Assert.That(editor.Plan!.Orders, Has.Count.EqualTo(4), "base + 3 averaging orders");
        Assert.That(editor.Revision, Is.EqualTo(revision + 2));
        Assert.That(editor.Evaluation!.Issues.Where(i => i.Code == "V01"), Is.Empty, "clamped input never produces a range error");
    }

    [Test]
    public void AveragingCount_KeepsTheActiveLimitAtAll_WhenItWasAll()
    {
        var editor = NewEditor();
        Assert.That(editor.Config.Averaging.MaxActive, Is.EqualTo(5), "default: limit = count");

        editor.SetNumber("averaging.count", 8m);
        Assert.That(editor.Config.Averaging.MaxActive, Is.EqualTo(8));

        editor.SetNumber("averaging.count", 2m);
        Assert.That(editor.Config.Averaging.MaxActive, Is.EqualTo(2));
    }

    [Test]
    public void AveragingCount_KeepsALowerActiveLimit_ButNeverAboveTheCount()
    {
        var editor = NewEditor();
        editor.SetNumber("averaging.maxActive", 3m);

        editor.SetNumber("averaging.count", 8m);
        Assert.That(editor.Config.Averaging.MaxActive, Is.EqualTo(3));

        editor.SetNumber("averaging.count", 2m);
        Assert.That(editor.Config.Averaging.MaxActive, Is.EqualTo(2));

        editor.SetNumber("averaging.count", 0m);
        Assert.That(editor.Config.Averaging.MaxActive, Is.EqualTo(1), "catalog minimum");
    }

    [Test]
    public void ActiveLimit_CannotExceedTheCount()
    {
        var editor = NewEditor();

        editor.SetNumber("averaging.maxActive", 9m);

        Assert.That(editor.Config.Averaging.MaxActive, Is.EqualTo(5));
    }

    // ---------------------------------------------------------------- presets & fixes

    [Test]
    public void ApplyPreset_TakesOnlyThePresetFields()
    {
        var editor = NewEditor();
        editor.SetInitialMargin(200m);
        editor.SetNumber("leverage", 5m);
        editor.SetDirection(TradeDirection.Short);
        editor.SetEnabled("stopLoss.enabled", true);

        editor.ApplyPreset("MidTerm");

        var config = editor.Config;
        Assert.That(config.InitialMargin, Is.EqualTo(200m));
        Assert.That(config.BaseOrder.Margin, Is.EqualTo(50m), "25 % base share");
        Assert.That(config.Averaging.Count, Is.EqualTo(5));
        Assert.That(config.Averaging.StepMultiplier, Is.EqualTo(1.2m));
        Assert.That(config.Averaging.AmountMultiplier, Is.EqualTo(1.3m));
        Assert.That(config.TakeProfit.Pct, Is.EqualTo(1.2m));
        Assert.That(config.Leverage, Is.EqualTo(5m), "kept");
        Assert.That(config.Direction, Is.EqualTo(TradeDirection.Short), "kept");
        Assert.That(config.StopLoss.Enabled, Is.True, "kept");
        Assert.That(editor.ActivePresetKey, Is.EqualTo("MidTerm"));
    }

    [Test]
    public void UndoPreset_RestoresTheConfigBeforeThePreset()
    {
        var editor = NewEditor();
        var before = editor.Config;

        editor.ApplyPreset("LongTerm");
        Assert.That(editor.CanUndoPreset, Is.True);

        Assert.That(editor.UndoPreset(), Is.True);
        Assert.That(editor.Config, Is.EqualTo(before));
        Assert.That(editor.CanUndoPreset, Is.False);
        Assert.That(editor.ActivePresetKey, Is.Null);
        Assert.That(editor.UndoPreset(), Is.False);
    }

    [Test]
    public void AnyOtherChange_EndsThePresetUndo()
    {
        var editor = NewEditor();
        editor.ApplyPreset("ShortTerm");

        editor.SetNumber("takeProfit.pct", 2m);

        Assert.That(editor.CanUndoPreset, Is.False);
        Assert.That(editor.ActivePresetKey, Is.Null);
    }

    [Test]
    public void LivePriceUpdates_KeepThePresetUndo()
    {
        var editor = NewEditor();
        editor.ApplyPreset("ShortTerm");

        editor.SetReferencePrice(81_000m);

        Assert.That(editor.CanUndoPreset, Is.True);
        Assert.That(editor.Plan!.AnchorPrice, Is.EqualTo(81_000m));
    }

    [Test]
    public void PresetIntoLiquidation_IsReported_AndTheLeverageFixRepairsIt()
    {
        // 1000 USDT: with 100 the small first averaging orders of LongTerm fall below 0.001 BTC after rounding (V02).
        var editor = NewEditor(availableCapital: 5000m);
        editor.SetInitialMargin(1000m);
        editor.SetMarginMode(MarginMode.Isolated);
        editor.SetNumber("leverage", 25m);

        editor.ApplyPreset("LongTerm");

        var v04 = editor.Evaluation!.Issues.Single(i => i.Code == "V04");
        Assert.That(v04.Severity, Is.EqualTo(ValidationSeverity.Error), "isolated: error");
        Assert.That(v04.Message, Does.Match(@"Liquidationspreis \([\d’']+(\.\d)?\)"), "price shown with the tick's precision (0.1), not 8 decimals");
        Assert.That(editor.Config.Leverage, Is.EqualTo(25m), "no silent correction");
        Assert.That(editor.IsFeasible, Is.False);

        editor.ApplyFix(v04.Fixes.Single());

        Assert.That(editor.Config.Leverage, Is.LessThan(25m));
        Assert.That(editor.Evaluation.Issues.Where(i => i.Code == "V04"), Is.Empty);
        Assert.That(editor.IsFeasible, Is.True, string.Join(Environment.NewLine, editor.Evaluation.Issues.Select(i => $"{i.Code}: {i.Message}")));
    }

    [Test]
    public void TakeProfitEstimate_IsTheFullLadderResult()
    {
        var editor = NewEditor(availableCapital: 50_000m);
        editor.SetInitialMargin(10_000m);

        var estimate = editor.TakeProfitEstimate!;

        // Positionswert = 10 000 USDT × 10 = 100 000; TP 1 % -> ≈ 1000 USDT gross, a little less because quantities
        // are rounded down to 0.001 BTC. (With 100 USDT the rounding alone costs about a third - see the V02 tests.)
        Assert.That(estimate.Gross, Is.EqualTo(1000m).Within(20m));
        Assert.That(estimate.Net, Is.LessThan(estimate.Gross));
        Assert.That(estimate, Is.EqualTo(editor.Plan!.LastOrder.ProfitAtTakeProfit));
    }

    // ---------------------------------------------------------------- switches & modes

    [Test]
    public void SwitchedOnOptionalFields_StartWithTheirDefaults()
    {
        var editor = NewEditor();

        editor.SetEnabled("risk.totalProfitTarget", true);
        editor.SetEnabled("risk.maxPrice", true);
        editor.SetEnabled("risk.minPrice", true);

        Assert.That(editor.Config.Risk.TotalProfitTarget, Is.EqualTo(new ThresholdSetting { Value = 20m, Unit = ThresholdUnit.PercentOfMargin }));
        Assert.That(editor.Config.Risk.MaxPrice, Is.EqualTo(88_000m), "10 % above the price");
        Assert.That(editor.Config.Risk.MinPrice, Is.EqualTo(72_000m), "10 % below the price");

        editor.SetEnabled("risk.maxPrice", false);
        Assert.That(editor.Config.Risk.MaxPrice, Is.Null);
    }

    [Test]
    public void PriceRange_StaysOffWithoutAKnownPrice()
    {
        var editor = new DcaConfigEditor(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"));

        editor.SetEnabled("risk.maxPrice", true);

        Assert.That(editor.Config.Risk.MaxPrice, Is.Null);
        Assert.That(editor.Evaluation, Is.Null, "no market, no evaluation");
        Assert.That(editor.IsFeasible, Is.False);
    }

    [Test]
    public void TrailingTakeProfit_GetsDefaults_AndLosesThemWhenRegularAgain()
    {
        var editor = NewEditor();

        editor.SetTakeProfitMode(TakeProfitMode.Trailing);
        Assert.That(editor.Config.TakeProfit.TrailingActivationPct, Is.EqualTo(1m));
        Assert.That(editor.Config.TakeProfit.TrailingDeviationPct, Is.EqualTo(0.3m));

        editor.SetTakeProfitMode(TakeProfitMode.Regular);
        Assert.That(editor.Config.TakeProfit.TrailingActivationPct, Is.Null);
        Assert.That(editor.Config.TakeProfit.TrailingDeviationPct, Is.Null);
        Assert.That(editor.Config, Is.EqualTo(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT")), "back to the default config");
    }

    [Test]
    public void SetMarket_ChangesSymbolAndReEvaluates()
    {
        var editor = new DcaConfigEditor(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"));

        editor.SetMarket("Bybit", "ETHUSDT", new DcaEditorMarket(TestData.EthPrice, TestData.EthRules()));

        Assert.That(editor.Config.Symbol, Is.EqualTo("ETHUSDT"));
        Assert.That(editor.Plan!.AnchorPrice, Is.EqualTo(TestData.EthPrice));
    }
}
