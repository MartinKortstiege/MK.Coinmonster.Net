using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Tests;

public class DcaConfigValidatorTests
{
    private static DcaEvaluation Evaluate(DcaBotConfig config, SymbolTradingRules? rules = null, decimal price = TestData.BtcPrice)
        => DcaConfigValidator.Evaluate(config, price, rules ?? TestData.BtcRules());

    private static IReadOnlyList<ValidationIssue> IssuesWithCode(DcaEvaluation evaluation, string code)
        => evaluation.Issues.Where(i => i.Code == code).ToList();

    /// <summary>Applies the issue's fix (by index) and re-evaluates.</summary>
    private static DcaEvaluation ApplyFix(DcaBotConfig config, ValidationIssue issue, int fixIndex = 0, SymbolTradingRules? rules = null)
        => Evaluate(issue.Fixes[fixIndex].Apply(config), rules);

    [Test]
    public void DefaultConfig_OnBtc_IsFeasibleWithoutAnyIssue()
    {
        var evaluation = Evaluate(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"));

        Assert.That(evaluation.Issues, Is.Empty, string.Join(Environment.NewLine, evaluation.Issues.Select(i => i.Message)));
        Assert.That(evaluation.IsFeasible, Is.True);
    }

    [Test]
    public void Tv1_IsFeasible()
    {
        var evaluation = Evaluate(TestData.Tv1());
        Assert.That(evaluation.HasErrors, Is.False, string.Join(Environment.NewLine, evaluation.Issues.Select(i => i.Message)));
    }

    // ---- V01 ----

    [Test]
    public void V01_ValueOutsideTheCatalogRange_IsAnError()
    {
        var config = TestData.Tv1() with { Averaging = TestData.Tv1().Averaging with { StepPct = 0m } };
        Assert.That(IssuesWithCode(Evaluate(config), "V01").Single().Severity, Is.EqualTo(ValidationSeverity.Error));

        var tooManyMultiplier = TestData.Tv1() with { Averaging = TestData.Tv1().Averaging with { AmountMultiplier = 3.5m } };
        Assert.That(IssuesWithCode(Evaluate(tooManyMultiplier), "V01"), Is.Not.Empty);
    }

    [Test]
    public void V01_MoreActiveOrdersThanOrders_IsAnErrorWithFix()
    {
        var config = TestData.Tv1() with { Averaging = TestData.Tv1().Averaging with { MaxActive = 5 } };
        var issue = IssuesWithCode(Evaluate(config), "V01").Single();

        Assert.That(issue.Fixes, Has.Count.EqualTo(1));
        var fixedEvaluation = ApplyFix(config, issue);
        Assert.That(IssuesWithCode(fixedEvaluation, "V01"), Is.Empty);
        Assert.That(issue.Fixes[0].Apply(config).Averaging.MaxActive, Is.EqualTo(3));
    }

    [Test]
    public void V01_TrailingTakeProfit_NeedsActivationAboveDeviation()
    {
        var missing = TestData.Tv1() with { TakeProfit = TestData.Tv1().TakeProfit with { Mode = TakeProfitMode.Trailing } };
        Assert.That(IssuesWithCode(Evaluate(missing), "V01"), Has.Count.EqualTo(1));

        var inverted = TestData.Tv1() with
        {
            TakeProfit = TestData.Tv1().TakeProfit with { Mode = TakeProfitMode.Trailing, TrailingActivationPct = 0.5m, TrailingDeviationPct = 0.5m }
        };
        Assert.That(IssuesWithCode(Evaluate(inverted), "V01"), Has.Count.EqualTo(1));

        var valid = TestData.Tv1() with
        {
            TakeProfit = TestData.Tv1().TakeProfit with { Mode = TakeProfitMode.Trailing, TrailingActivationPct = 1m, TrailingDeviationPct = 0.3m }
        };
        Assert.That(IssuesWithCode(Evaluate(valid), "V01"), Is.Empty);
    }

    [Test]
    public void V01_EntryGatesAreNotSupportedInStageOne()
    {
        var config = TestData.Tv1() with { EntryGates = [new EntryGateDefinition { Kind = "MarketPhase" }] };
        Assert.That(IssuesWithCode(Evaluate(config), "V01").Single().Message, Does.Contain("MarketPhase"));
    }

    [Test]
    public void V01_LadderReachingHundredPercent_CannotBePlanned()
    {
        var config = TestData.Tv1() with { Averaging = TestData.Tv1().Averaging with { Count = 10, StepPct = 20m, MaxActive = 3 } };
        var evaluation = Evaluate(config);

        Assert.That(evaluation.Plan, Is.Null);
        Assert.That(IssuesWithCode(evaluation, "V01"), Is.Not.Empty);
    }

    [Test]
    public void V01_MissingReferencePrice_CannotBePlanned()
    {
        var evaluation = Evaluate(TestData.Tv1(), price: 0m);

        Assert.That(evaluation.Plan, Is.Null);
        Assert.That(evaluation.IsFeasible, Is.False);
        Assert.That(IssuesWithCode(evaluation, "V01"), Is.Not.Empty);
    }

    // ---- V02 ----

    [Test]
    public void V02_TooSmallBaseOrder_IsAnErrorAndTheFixRaisesTheMarginToTheMinimum()
    {
        var config = TestData.Tv1() with { BaseOrder = TestData.Tv1().BaseOrder with { Margin = 3m } };
        var issue = IssuesWithCode(Evaluate(config), "V02").Single();

        Assert.That(issue.Severity, Is.EqualTo(ValidationSeverity.Error));
        var fixedConfig = issue.Fixes.Single().Apply(config);
        Assert.That(fixedConfig.BaseOrder.Margin, Is.EqualTo(8m), "0.001 BTC × 80 000 / 10x");
        Assert.That(IssuesWithCode(Evaluate(fixedConfig), "V02"), Is.Empty);
    }

    [Test]
    public void V02_BaseMarginFix_NeverGoesBelowTheCatalogMinimum()
    {
        // A very cheap coin: the exchange minimum (1 unit, 5 USDT) needs only 0.50 USDT margin at 10x - the fix
        // must still respect the catalog's 1 USDT minimum instead of producing a V01 error.
        var cheapRules = new SymbolTradingRules(TickSize: 0.0001m, QtyStep: 1m, MinQty: 1m, MinNotional: 5m, MaxLeverage: 50m,
            MaintenanceMarginRate: 0.01m, MakerFeeRate: 0.0002m, TakerFeeRate: 0.00055m);
        var config = DcaBotConfig.CreateDefault("Bybit", "CHEAPUSDT") with
        {
            BaseOrder = new BaseOrderSettings { Margin = 0.2m },
            Averaging = new AveragingSettings { Count = 0, Margin = 0m, MaxActive = 1 }
        };

        var issue = Evaluate(config, cheapRules, price: 0.5m).Issues.Single(i => i.Code == "V02");
        var fixedConfig = issue.Fixes.Single().Apply(config);

        Assert.That(fixedConfig.BaseOrder.Margin, Is.EqualTo(1m));
        Assert.That(Evaluate(fixedConfig, cheapRules, price: 0.5m).Issues.Where(i => i.Code is "V01" or "V02"), Is.Empty);
    }

    [Test]
    public void V02_TooSmallAveragingOrders_OfferFewerOrdersOrMoreMargin()
    {
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with
        {
            Averaging = new AveragingSettings { Margin = 20m, Count = 5, StepPct = 1m, MaxActive = 5 }
        };
        var issue = IssuesWithCode(Evaluate(config), "V02").Single();

        Assert.That(issue.Fixes, Has.Count.EqualTo(2));

        var fewer = issue.Fixes[0].Apply(config);
        Assert.That(fewer.Averaging.Count, Is.EqualTo(2), "10 USDT × 10x per order still reaches 0.001 BTC, 3 orders don't");
        Assert.That(fewer.Averaging.MaxActive, Is.EqualTo(2));
        Assert.That(IssuesWithCode(Evaluate(fewer), "V02"), Is.Empty);

        var moreMargin = issue.Fixes[1].Apply(config);
        Assert.That(moreMargin.Averaging.Count, Is.EqualTo(5));
        Assert.That(IssuesWithCode(Evaluate(moreMargin), "V02"), Is.Empty);
    }

    [Test]
    public void V02_ShortWithEqualAmounts_SizesTheMarginFixForTheHighestPricedOrder()
    {
        // Short + amount multiplier 1: the last order (highest price) gets the smallest quantity.
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT", TradeDirection.Short) with
        {
            Averaging = new AveragingSettings { Margin = 40m, Count = 5, StepPct = 2m, MaxActive = 5 }
        };
        var issue = IssuesWithCode(Evaluate(config), "V02").Single();

        var moreMargin = issue.Fixes.Last().Apply(config);
        Assert.That(IssuesWithCode(Evaluate(moreMargin), "V02"), Is.Empty);
    }

    // ---- V03 ----

    [Test]
    public void V03_LeverageAboveSymbolMaximum_IsAnErrorWithFix()
    {
        var config = TestData.Tv1() with { Leverage = 20m };
        var rules = TestData.BtcRules(maxLeverage: 15m);
        var issue = IssuesWithCode(Evaluate(config, rules), "V03").Single();

        Assert.That(issue.Severity, Is.EqualTo(ValidationSeverity.Error));
        var fixedConfig = issue.Fixes.Single().Apply(config);
        Assert.That(fixedConfig.Leverage, Is.EqualTo(15m));
        Assert.That(IssuesWithCode(Evaluate(fixedConfig, rules), "V03").Single().Severity, Is.EqualTo(ValidationSeverity.Warning), "15x is still above 10x");
    }

    [Test]
    public void V03_HighLeverage_IsAWarning_AndUnknownMaximumIsNotCheckable()
    {
        Assert.That(IssuesWithCode(Evaluate(TestData.Tv1() with { Leverage = 12m }), "V03").Single().Severity, Is.EqualTo(ValidationSeverity.Warning));
        Assert.That(IssuesWithCode(Evaluate(TestData.Tv1()), "V03"), Is.Empty, "exactly 10x is fine");

        var unknown = IssuesWithCode(Evaluate(TestData.Tv1(), TestData.BtcRules(maxLeverage: null)), "V03").Single();
        Assert.That(unknown.Severity, Is.EqualTo(ValidationSeverity.Warning));
        Assert.That(unknown.Message, Does.Contain("unbekannt"));
    }

    // ---- V04 ----

    [Test]
    public void V04_LiquidationInsideTheLadder_IsAnErrorForIsolated_WithLeverageFix()
    {
        var config = TestData.Tv1() with { Leverage = 50m, StopLoss = TestData.Tv1().StopLoss with { Enabled = false } };
        var issue = IssuesWithCode(Evaluate(config), "V04").Single();

        Assert.That(issue.Severity, Is.EqualTo(ValidationSeverity.Error));
        var fixedConfig = issue.Fixes.Single().Apply(config);
        Assert.That(fixedConfig.Leverage, Is.LessThan(50m));
        Assert.That(IssuesWithCode(Evaluate(fixedConfig), "V04"), Is.Empty);

        // The fix picks the HIGHEST safe leverage: one step more must fail again.
        var oneMore = fixedConfig with { Leverage = fixedConfig.Leverage + 1 };
        Assert.That(IssuesWithCode(Evaluate(oneMore), "V04"), Is.Not.Empty);
    }

    [Test]
    public void V04_ForCross_IsOnlyAWarning()
    {
        var config = TestData.Tv1() with { Leverage = 50m, MarginMode = MarginMode.Cross, StopLoss = TestData.Tv1().StopLoss with { Enabled = false } };
        Assert.That(IssuesWithCode(Evaluate(config), "V04").Single().Severity, Is.EqualTo(ValidationSeverity.Warning));
    }

    // ---- V05 ----

    [Test]
    public void V05_StopLossBeyondLiquidation_IsAnError()
    {
        var config = TestData.Tv1() with { StopLoss = TestData.Tv1().StopLoss with { Pct = 30m } };
        var issue = IssuesWithCode(Evaluate(config), "V05").Single();

        Assert.That(issue.Severity, Is.EqualTo(ValidationSeverity.Error));
    }

    [Test]
    public void V05_StopLossInFrontOfAveragingOrders_IsAWarning()
    {
        // SL 2 % below A_max (77 684) = 76 130.4 - MO 3 at 75 632 can never fill.
        var config = TestData.Tv1() with { StopLoss = TestData.Tv1().StopLoss with { Pct = 2m } };
        var issue = IssuesWithCode(Evaluate(config), "V05").Single();

        Assert.That(issue.Severity, Is.EqualTo(ValidationSeverity.Warning));
        Assert.That(issue.Message, Does.Contain("MO 3"));
    }

    [Test]
    public void V05_DisabledStopLoss_IsNotChecked()
    {
        var config = TestData.Tv1() with { StopLoss = TestData.Tv1().StopLoss with { Enabled = false, Pct = 30m } };
        Assert.That(IssuesWithCode(Evaluate(config), "V05"), Is.Empty);
    }

    // ---- V06 ----

    [Test]
    public void V06_MinNotBelowMax_IsAnError()
    {
        var config = TestData.Tv1() with { Risk = TestData.Tv1().Risk with { MinPrice = 90000m, MaxPrice = 90000m } };
        Assert.That(IssuesWithCode(Evaluate(config), "V06").Single().Severity, Is.EqualTo(ValidationSeverity.Error));
    }

    [Test]
    public void V06_PriceOrOrdersOutsideTheRange_AreWarnings()
    {
        var priceOutside = TestData.Tv1() with { Risk = TestData.Tv1().Risk with { MaxPrice = 70000m } };
        var issues = IssuesWithCode(Evaluate(priceOutside), "V06");
        Assert.That(issues.Select(i => i.Severity), Is.All.EqualTo(ValidationSeverity.Warning));
        Assert.That(issues.Any(i => i.Message.Contains("aktuelle Preis")), Is.True);

        var lastOrderOutside = TestData.Tv1() with { Risk = TestData.Tv1().Risk with { MinPrice = 77000m } };
        var orderIssue = IssuesWithCode(Evaluate(lastOrderOutside), "V06").Single();
        Assert.That(orderIssue.Severity, Is.EqualTo(ValidationSeverity.Warning));
        Assert.That(orderIssue.Message, Does.Contain("MO 3"));
    }

    // ---- V07 ----

    [Test]
    public void V07_TakeProfitBelowRoundTripFees_IsAWarningWithFix()
    {
        // Limit in + limit out = 2 × 0.02 % = 0.04 %.
        var config = TestData.Tv1() with { TakeProfit = TestData.Tv1().TakeProfit with { Pct = 0.03m } };
        var issue = IssuesWithCode(Evaluate(config), "V07").Single();

        Assert.That(issue.Severity, Is.EqualTo(ValidationSeverity.Warning));
        var fixedConfig = issue.Fixes.Single().Apply(config);
        Assert.That(fixedConfig.TakeProfit.Pct, Is.EqualTo(0.05m));
        Assert.That(IssuesWithCode(Evaluate(fixedConfig), "V07"), Is.Empty);
    }

    [Test]
    public void V07_MarketOrdersCostMoreFees()
    {
        // Market in (0.055 %) + market out (0.055 %) = 0.11 % > 0.1 %.
        var config = TestData.Tv1() with
        {
            BaseOrder = TestData.Tv1().BaseOrder with { OrderType = DcaOrderType.Market },
            TakeProfit = TestData.Tv1().TakeProfit with { Pct = 0.1m, OrderType = DcaOrderType.Market }
        };
        Assert.That(IssuesWithCode(Evaluate(config), "V07"), Has.Count.EqualTo(1));
    }

    // ---- V08 ----

    [TestCase(2.5, true)]
    [TestCase(2.0, false)]
    public void V08_AmountMultiplierAboveTwo_IsAMartingaleWarning(decimal multiplier, bool expectWarning)
    {
        var config = TestData.Tv1() with { Averaging = TestData.Tv1().Averaging with { AmountMultiplier = multiplier } };
        var issues = IssuesWithCode(Evaluate(config), "V08");

        Assert.That(issues, expectWarning ? Has.Count.EqualTo(1) : Is.Empty);
        Assert.That(issues.Select(i => i.Severity), Is.All.EqualTo(ValidationSeverity.Warning));
    }

    // ---- without plan ----

    [Test]
    public void Validate_WithoutPlan_RunsOnlyConfigLevelRules()
    {
        var config = TestData.Tv1() with { BaseOrder = TestData.Tv1().BaseOrder with { Margin = 3m }, Leverage = 20m };
        var issues = DcaConfigValidator.Validate(config, plan: null, TestData.BtcRules(maxLeverage: 15m));

        Assert.That(issues.Select(i => i.Code), Does.Contain("V03"));
        Assert.That(issues.Select(i => i.Code), Does.Not.Contain("V02").And.Not.Contain("V04").And.Not.Contain("V05"));
    }
}
