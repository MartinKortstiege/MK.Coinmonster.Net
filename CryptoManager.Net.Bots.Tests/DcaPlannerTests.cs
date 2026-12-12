using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Tests;

public class DcaPlannerTests
{
    /// <summary>Test vector TV-1 of ARCHITEKTUR §5.8, number for number (hand-calculated, independently re-checked).</summary>
    [Test]
    public void Tv1_Long_MatchesTheTestVector()
    {
        var plan = DcaPlanner.Plan(TestData.Tv1(), TestData.BtcPrice, TestData.BtcRules());

        Assert.That(plan.Orders, Has.Count.EqualTo(4));
        Assert.That(plan.Orders.Select(o => o.Role), Is.EqualTo(new[] { PlannedOrderRole.Base, PlannedOrderRole.Averaging, PlannedOrderRole.Averaging, PlannedOrderRole.Averaging }));
        Assert.That(plan.Orders.Select(o => o.DeviationPct), Is.EqualTo(new[] { 0m, 1.5m, 3.3m, 5.46m }));
        Assert.That(plan.Orders.Select(o => o.Price), Is.EqualTo(new[] { 80000m, 78800m, 77360m, 75632m }));
        Assert.That(plan.Orders.Select(o => Math.Round(o.Margin, 6)), Is.EqualTo(new[] { 25m, 15.789474m, 23.684211m, 35.526316m }));
        Assert.That(plan.Orders.Select(o => o.Quantity), Is.EqualTo(new[] { 0.003m, 0.002m, 0.003m, 0.004m }));
        Assert.That(plan.Orders.Select(o => o.Notional), Is.EqualTo(new[] { 240m, 157.6m, 232.08m, 302.528m }));
        Assert.That(plan.Orders.Select(o => o.AveragePriceAfter), Is.EqualTo(new[] { 80000m, 79520m, 78710m, 77684m }));
        Assert.That(plan.Orders.Select(o => o.TakeProfitPriceAfter), Is.EqualTo(new[] { 80800m, 80315.2m, 79497.1m, 78460.9m }));

        Assert.That(plan.MaxWeightedAveragePrice, Is.EqualTo(77684m));
        Assert.That(plan.StopLossPrice, Is.EqualTo(73799.8m));
        Assert.That(plan.Orders.Select(o => o.StopLossPriceAfter), Is.All.EqualTo(73799.8m), "SL relative to the max. weighted average is fixed for the whole cycle");
        Assert.That(plan.CoveragePct, Is.EqualTo(5.46m));
        Assert.That(plan.PlannedMargin, Is.EqualTo(100m));
        Assert.That(plan.BoundMargin, Is.EqualTo(93.2208m));
        Assert.That(plan.RoundingRemainder, Is.EqualTo(6.7792m));
        Assert.That(plan.LastOrder.LiquidationPriceIsolated, Is.EqualTo(70266.93m).Within(0.01m));
        Assert.That(plan.LastOrder.LiquidationPrice, Is.EqualTo(plan.LastOrder.LiquidationPriceIsolated), "TV-1 is isolated");
    }

    [Test]
    public void Tv1_Long_BaseOnlyProfitEstimate_MatchesBitsgapDisplayAndNetsFees()
    {
        var plan = DcaPlanner.Plan(TestData.Tv1(), TestData.BtcPrice, TestData.BtcRules());
        var profit = plan.BaseOrder.ProfitAtTakeProfit;

        // Bitsgap's "GuV ≈" = notional × TP % = 240 × 1 %; net = minus maker fee in (240) and out (0.003 × 80 800).
        Assert.That(profit.Gross, Is.EqualTo(2.4m));
        Assert.That(profit.Fees, Is.EqualTo(0.048m + 0.04848m));
        Assert.That(profit.Net, Is.EqualTo(2.30352m));
    }

    [Test]
    public void Tv1_Short_IsMirroredWithMirroredRoundingDirections()
    {
        var plan = DcaPlanner.Plan(TestData.Tv1(TradeDirection.Short), TestData.BtcPrice, TestData.BtcRules());

        // Short ladder above the anchor, rounded UP (away from the market); TP below the average rounded DOWN;
        // SL above the max. weighted average rounded DOWN (towards the entry).
        Assert.That(plan.Orders.Select(o => o.Price), Is.EqualTo(new[] { 80000m, 81200m, 82640m, 84368m }));
        Assert.That(plan.Orders.Select(o => o.Quantity), Is.EqualTo(new[] { 0.003m, 0.001m, 0.002m, 0.004m }));
        Assert.That(plan.Orders.Select(o => o.Notional), Is.EqualTo(new[] { 240m, 81.2m, 165.28m, 337.472m }));
        Assert.That(plan.Orders.Select(o => o.AveragePriceAfter), Is.EqualTo(new[] { 80000m, 80300m, 81080m, 82395.2m }));
        Assert.That(plan.Orders.Select(o => o.TakeProfitPriceAfter), Is.EqualTo(new[] { 79200m, 79497m, 80269.2m, 81571.2m }));
        Assert.That(plan.StopLossPrice, Is.EqualTo(86514.9m));
        Assert.That(plan.BoundMargin, Is.EqualTo(82.3952m));
        Assert.That(plan.LastOrder.LiquidationPriceIsolated, Is.EqualTo(90183.80m).Within(0.01m));
        Assert.That(plan.BaseOrder.ProfitAtTakeProfit.Gross, Is.EqualTo(2.4m), "0.003 × (80 000 − 79 200)");
    }

    [Test]
    public void EqualMultipliers_DistributeDistanceAndMarginEvenly()
    {
        var config = TestData.Tv1() with
        {
            Averaging = TestData.Tv1().Averaging with { Margin = 100m, Count = 4, StepPct = 1m, StepMultiplier = 1m, AmountMultiplier = 1m, MaxActive = 4 }
        };

        var plan = DcaPlanner.Plan(config, TestData.BtcPrice, TestData.BtcRules());

        Assert.That(plan.Orders.Skip(1).Select(o => o.DeviationPct), Is.EqualTo(new[] { 1m, 2m, 3m, 4m }));
        Assert.That(plan.Orders.Skip(1).Select(o => o.Margin), Is.All.EqualTo(25m));
        Assert.That(plan.Orders.Skip(1).Select(o => o.Price), Is.EqualTo(new[] { 79200m, 78400m, 77600m, 76800m }));
        Assert.That(plan.CoveragePct, Is.EqualTo(4m));
    }

    [Test]
    public void CrossLiquidation_IsBackedByTheAccountEquity()
    {
        var config = TestData.Tv1() with { MarginMode = MarginMode.Cross };
        var plan = DcaPlanner.Plan(config, TestData.BtcPrice, TestData.BtcRules());

        // Default cross equity = initial margin (100). (A·Q − 100) / (Q · (1 − 0.005)).
        Assert.That(plan.CrossAccountEquity, Is.EqualTo(100m));
        Assert.That(plan.BaseOrder.LiquidationPriceCross, Is.EqualTo(46901.17m).Within(0.01m));
        Assert.That(plan.LastOrder.LiquidationPriceCross, Is.EqualTo(69699.16m).Within(0.01m));
        Assert.That(plan.LastOrder.LiquidationPrice, Is.EqualTo(plan.LastOrder.LiquidationPriceCross));

        // Before all averaging orders filled, the unused margin backs the cross position - isolated has only the
        // filled orders' margin, so its liquidation price is much closer.
        Assert.That(plan.BaseOrder.LiquidationPriceCross, Is.LessThan(plan.BaseOrder.LiquidationPriceIsolated!.Value));

        var richer = DcaPlanner.Plan(config, TestData.BtcPrice, TestData.BtcRules(), crossAccountEquity: 1000m);
        Assert.That(richer.LastOrder.LiquidationPriceCross, Is.EqualTo(0m), "more margin than position value: no positive liquidation price");
    }

    [Test]
    public void TakeProfitRelativeToBaseOrderPrice_DoesNotMoveWithTheAverage()
    {
        var config = TestData.Tv1() with { TakeProfit = TestData.Tv1().TakeProfit with { Reference = TakeProfitReference.BaseOrderPrice } };
        var plan = DcaPlanner.Plan(config, TestData.BtcPrice, TestData.BtcRules());

        Assert.That(plan.Orders.Select(o => o.TakeProfitPriceAfter), Is.All.EqualTo(80800m));
    }

    [Test]
    public void StopLossRelativeToAveragePrice_MovesWithEveryFill()
    {
        var config = TestData.Tv1() with { StopLoss = TestData.Tv1().StopLoss with { Reference = StopLossReference.AveragePrice } };
        var plan = DcaPlanner.Plan(config, TestData.BtcPrice, TestData.BtcRules());

        // A_k × 0.95, rounded towards the entry (up for a Long).
        Assert.That(plan.Orders.Select(o => o.StopLossPriceAfter), Is.EqualTo(new decimal?[] { 76000m, 75544m, 74774.5m, 73799.8m }));
    }

    [Test]
    public void DisabledStopLoss_HasNoStopPrices()
    {
        var config = TestData.Tv1() with { StopLoss = TestData.Tv1().StopLoss with { Enabled = false } };
        var plan = DcaPlanner.Plan(config, TestData.BtcPrice, TestData.BtcRules());

        Assert.That(plan.StopLossPrice, Is.Null);
        Assert.That(plan.Orders.Select(o => o.StopLossPriceAfter), Is.All.Null);
    }

    [Test]
    public void WithoutAveragingOrders_ThePlanIsJustTheBaseOrder()
    {
        var config = TestData.Tv1() with { Averaging = TestData.Tv1().Averaging with { Count = 0 } };
        var plan = DcaPlanner.Plan(config, TestData.BtcPrice, TestData.BtcRules());

        Assert.That(plan.Orders, Has.Count.EqualTo(1));
        Assert.That(plan.CoveragePct, Is.Zero);
        Assert.That(plan.MaxWeightedAveragePrice, Is.EqualTo(TestData.BtcPrice));
    }

    [Test]
    public void MissingMaintenanceMarginRate_FallsBackToOnePercent()
    {
        var plan = DcaPlanner.Plan(TestData.Tv1(), TestData.BtcPrice, TestData.BtcRules(maintenanceMarginRate: null));

        Assert.That(plan.MaintenanceMarginRate, Is.EqualTo(SymbolTradingRules.DefaultMaintenanceMarginRate));
        Assert.That(SymbolTradingRules.DefaultMaintenanceMarginRate, Is.EqualTo(0.01m));
        // 77 684 × 0.9 / 0.99
        Assert.That(plan.LastOrder.LiquidationPriceIsolated, Is.EqualTo(70621.82m).Within(0.01m));
    }

    [Test]
    public void TrailingTakeProfit_ReportsTheActivationPriceAndAConservativeExit()
    {
        var config = TestData.Tv1() with
        {
            TakeProfit = TestData.Tv1().TakeProfit with { Mode = TakeProfitMode.Trailing, TrailingActivationPct = 1m, TrailingDeviationPct = 0.3m }
        };
        var plan = DcaPlanner.Plan(config, TestData.BtcPrice, TestData.BtcRules());

        Assert.That(plan.Orders[1].TakeProfitPriceAfter, Is.EqualTo(80315.2m), "activation = 79 520 × 1.01");
        // Worst exit right after activation: 80 315.2 × 0.997, closed as market order (taker).
        var exit = 80315.2m * 0.997m;
        Assert.That(plan.Orders[1].ProfitAtTakeProfit.Gross, Is.EqualTo(0.005m * (exit - 79520m)));
    }

    [Test]
    public void InputsThatCannotBePlanned_AreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DcaPlanner.Plan(TestData.Tv1(), 0m, TestData.BtcRules()));
        Assert.Throws<ArgumentOutOfRangeException>(() => DcaPlanner.Plan(TestData.Tv1() with { Leverage = 0m }, TestData.BtcPrice, TestData.BtcRules()));

        var beyondHundredPercent = TestData.Tv1() with { Averaging = TestData.Tv1().Averaging with { Count = 10, StepPct = 20m } };
        Assert.Throws<ArgumentOutOfRangeException>(() => DcaPlanner.Plan(beyondHundredPercent, TestData.BtcPrice, TestData.BtcRules()));
    }

    [Test]
    public void Ladder_AveragingMarginsSumUpToTheConfiguredTotal()
    {
        var margins = DcaLadder.AveragingMargins(75m, 3, 1.5m);
        Assert.That(margins.Sum(), Is.EqualTo(75m).Within(0.0000000001m));
        Assert.That(DcaLadder.GeometricSum(1.2m, 3), Is.EqualTo(3.64m));
        Assert.That(DcaLadder.StepForCoverage(5.46m, 1.2m, 3), Is.EqualTo(1.5m));
        Assert.That(DcaLadder.CoveragePct(1.5m, 1.2m, 3), Is.EqualTo(5.46m));
    }
}
