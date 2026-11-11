using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Market;
using NUnit.Framework.Interfaces;
using static CryptoManager.Net.Bots.Tests.EngineHarness;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>
/// "Leiter bis zum Level" (DCA-23, ARCHITEKTUR §9.8 C, test §9.8 G 5): TV-1 (anchor 80 000, step 1.5 % ×1.2, 3 MOs) with the
/// ladder ending 0.2 % before the stop's level - the step follows from §5.2. Every harness is also checked for S16/S17.
/// </summary>
public class LadderToLevelTests
{
    private readonly List<EngineHarness> _harnesses = [];

    [TearDown]
    public void VerifyReplay()
    {
        try
        {
            if (TestContext.CurrentContext.Result.Outcome.Status == TestStatus.Passed)
            {
                foreach (var harness in _harnesses)
                {
                    harness.VerifyDeterminismAndSnapshots();
                }
            }
        }
        finally
        {
            _harnesses.Clear();
        }
    }

    private static readonly LevelStopLossSettings ToLevel = new()
    {
        Families = [LevelFamily.VwapWeek, LevelFamily.VwapMonth], Ladder = LevelLadder.ToLevel, BreakEven = new BreakEvenSettings { Enabled = false }
    };

    private static DcaBotConfig Config(TradeDirection direction = TradeDirection.Long, LevelStopLossSettings? settings = null, LevelTakeProfitSettings? levelTp = null)
    {
        var tv1 = TestData.Tv1(direction);
        return tv1 with
        {
            TakeProfit = tv1.TakeProfit with { Pct = 10m },
            Dynamics = new DynamicsSettings { LevelStopLoss = settings ?? ToLevel, LevelTakeProfit = levelTp }
        };
    }

    private EngineHarness Harness(DcaBotConfig config)
    {
        var harness = new EngineHarness(config);
        _harnesses.Add(harness);
        return harness;
    }

    private static MarketContext Levels(double minute, double? week = null, double? month = null, double? pocWeek = null)
    {
        var features = new Dictionary<string, double>();
        if (week is { } w)
        {
            features["vwap(week)@1m"] = w;
        }

        if (month is { } m)
        {
            features["vwap(month)@1m"] = m;
        }

        if (pocWeek is { } p)
        {
            features["poc(week)@1m"] = p;
        }

        return new MarketContext(At(minute), MarketPhase.Unknown, features);
    }

    private static IReadOnlyList<BotCommand> Candle(EngineHarness h, double minute, decimal close, MarketContext context)
        => h.Send(new CandleClosed(At(minute), new Candle(At(minute - 1), close, close, close, close, 1m), context));

    [Test]
    public void Long_TheLadderEndsAboveTheNearestLevel_TheStopBelowIt()
    {
        // Week VWAP 77 000: last MO 77 000 · 1.002 = 77 154 → coverage (80 000 − 77 154) / 800 = 3.5575 %; stop 76 846.
        var h = Harness(Config());
        h.Start(80000m);
        Candle(h, 1, 80000m, Levels(1, 77000, 74000));
        var filled = h.FillAtLimit("1-B0r0", 1.2);

        var mos = Actions(filled).OfType<PlaceOrder>().Where(o => o.Ref.Role == OrderRole.Averaging).ToList();
        Assert.That(mos, Has.Count.EqualTo(3));
        Assert.That(mos.Select(o => o.Price!.Value), Has.All.GreaterThan(77000m * 1.0019m), "the whole ladder lies above the level");
        Assert.That(mos[^1].Price, Is.EqualTo(77154m).Within(0.1m));
        Assert.That(Actions(filled), Does.Contain(new SetPositionStop(PositionStopKind.StopLoss, 76846m)));
        Assert.That(h.Cycle.LadderCoveragePct, Is.EqualTo(3.5575m).Within(0.0001m));
        Assert.That(h.Cycle.StopLossLevel!.Family, Is.EqualTo(LevelFamily.VwapWeek));
        Assert.That(Journals(filled, BotJournalEventType.BaseOrderFilled).Single().Trace.Message,
            Is.EqualTo("Basisorder gefüllt bei 80000. Leiter bis zum Level: Abdeckung 3.56 %, MOs bis 77154 über Wochen-VWAP 77000."));

        var stopped = h.Send(new PositionChangedExternally(At(3), 0m, null, ExternalChangeReason.StopLoss, 76846m, 0m));
        Assert.That(stopped.OfType<CycleClosed>().Single().Summary.LadderCoveragePct, Is.EqualTo(3.5575m).Within(0.0001m));
    }

    [Test]
    public void Short_IsMirrored()
    {
        // Week VWAP 83 000 above: last MO 83 000 · 0.998 = 82 834 → coverage 3.5425 %; stop 83 166.
        var h = Harness(Config(TradeDirection.Short));
        h.Start(80000m);
        Candle(h, 1, 80000m, Levels(1, 83000, 86000));
        var filled = h.FillAtLimit("1-B0r0", 1.2);

        var mos = Actions(filled).OfType<PlaceOrder>().Where(o => o.Ref.Role == OrderRole.Averaging).ToList();
        Assert.That(mos, Has.Count.EqualTo(3));
        Assert.That(mos.Select(o => o.Price!.Value), Has.All.LessThan(83000m * 0.9981m), "the whole ladder lies below the level");
        Assert.That(mos[^1].Price, Is.EqualTo(82834m).Within(0.1m));
        Assert.That(Actions(filled), Does.Contain(new SetPositionStop(PositionStopKind.StopLoss, 83166m)));
        Assert.That(h.Cycle.LadderCoveragePct, Is.EqualTo(3.5425m).Within(0.0001m));
    }

    [Test]
    public void TheFittedLadder_PassesV02AndV04_InBothDirections()
    {
        var context = new DcaValidationContext { IndicatorsAvailable = true };
        foreach (var (direction, week) in new[] { (TradeDirection.Long, 77000.0), (TradeDirection.Short, 83000.0) })
        {
            var config = Config(direction);
            var fit = LevelStopLoss.FitLadder(ToLevel, config, Levels(1, week), 80000m, TestData.BtcRules(), out _)!;
            var dir = direction.Sign();
            Assert.That(fit.Plan.Orders.Skip(1).Select(o => dir * (o.Price - fit.Stop.LevelPrice)), Has.All.GreaterThan(0m), $"{direction}: MOs before the level");
            Assert.That(dir * (fit.Stop.Price - fit.Plan.LastOrder.LiquidationPrice!.Value), Is.GreaterThan(0m), $"{direction}: stop before the liquidation");

            var fitted = config with
            {
                Averaging = config.Averaging with { StepPct = DcaLadder.StepForCoverage(fit.CoveragePct, config.Averaging.StepMultiplier, config.Averaging.Count) }
            };
            var issues = DcaConfigValidator.Evaluate(fitted, 80000m, TestData.BtcRules(), context).Issues;
            Assert.That(issues.Where(i => i.Code is "V02" or "V04" && i.Severity == ValidationSeverity.Error), Is.Empty, $"{direction}");
        }
    }

    [Test]
    public void ALevelTooClose_IsSkipped_ForTheNextOne_OrBlocksTheStart()
    {
        // Week VWAP 79 500: coverage 0.43 % < 1 % - the month VWAP 76 000 takes the ladder.
        var h = Harness(Config());
        h.Start(80000m);
        Candle(h, 1, 80000m, Levels(1, 79500, 76000));
        h.FillAtLimit("1-B0r0", 1.2);
        Assert.That(h.Cycle.StopLossLevel!.Family, Is.EqualTo(LevelFamily.VwapMonth));
        Assert.That(h.Cycle.StopLossPrice, Is.EqualTo(75848m));

        var blocked = Harness(Config());
        blocked.Start(80000m);
        Assert.That(Actions(Candle(blocked, 1, 80000m, Levels(1, 79500))), Is.Empty);
        Assert.That(blocked.State.Gates.BlockingGates, Is.EqualTo("Leiter passt nicht"));
        Assert.That(Journals(blocked.All, BotJournalEventType.GateBlocked).Last().Trace.Message,
            Is.EqualTo("Zyklusstart gesperrt: Leiter passt nicht: die Leiter passt über kein Level (Mindestabdeckung, Liquidation)"));

        var smaller = Harness(Config(settings: ToLevel with { LadderMinPct = 0.3m }));
        smaller.Start(80000m);
        Assert.That(Actions(Candle(smaller, 1, 80000m, Levels(1, 79500))).OfType<PlaceOrder>().Single().Ref.ToString(), Is.EqualTo("1-B0r0"));
    }

    [Test]
    public void WithThePercentFallback_WithoutAFit_TheConfiguredLadderAndThePercentStopApply()
    {
        var h = Harness(Config(settings: ToLevel with { Fallback = LevelFallback.Percent }));
        h.Start(80000m);
        Candle(h, 1, 80000m, Levels(1, month: 85000));
        var filled = h.FillAtLimit("1-B0r0", 1.2);
        Assert.That(Actions(filled).OfType<PlaceOrder>().Where(o => o.Ref.Role == OrderRole.Averaging).Select(o => o.Price),
            Is.EqualTo(new decimal?[] { 78800m, 77360m, 75632m }), "TV-1 as configured");
        Assert.That(Actions(filled), Does.Contain(new SetPositionStop(PositionStopKind.StopLoss, 73799.8m)));
        Assert.That(Journals(filled, BotJournalEventType.BaseOrderFilled).Single().Trace.Message, Does.EndWith("Leiter passt nicht über das Level – feste Leiter."));
        Assert.That(h.Cycle.LadderCoveragePct, Is.Null);
    }

    [Test]
    public void TheRrStartCheck_CountsWithTheCloserStop()
    {
        // TP before the week POC 90 000 at 89 910. Fixed ladder: stop 73 852 under the month VWAP, RR 1.61 - no start.
        // Ladder to the week VWAP 77 000: stop 76 846, RR 3.14 - start.
        var levelTp = new LevelTakeProfitSettings { Families = [LevelFamily.PocWeek], MaxPct = 20m };
        var fixedLadder = Harness(Config(settings: ToLevel with { Ladder = LevelLadder.Fixed }, levelTp: levelTp));
        fixedLadder.Start(80000m);
        Assert.That(Actions(Candle(fixedLadder, 1, 80000m, Levels(1, 77000, 74000, 90000))), Is.Empty);
        Assert.That(fixedLadder.State.Gates.BlockingGates, Is.EqualTo("RR zu klein"));

        var toLevel = Harness(Config(levelTp: levelTp));
        toLevel.Start(80000m);
        Assert.That(Actions(Candle(toLevel, 1, 80000m, Levels(1, 77000, 74000, 90000))).OfType<PlaceOrder>().Single().Ref.ToString(), Is.EqualTo("1-B0r0"));
    }

    [Test]
    public void TheOptimizer_SearchesTheMinimumCoverage_OnlyWithTheLadderToTheLevel()
    {
        var slot = Optimization.DynamicsSlot.Of(Config()).Single();
        Assert.That(slot.Dimensions.Select(d => d.Descriptor.Path), Is.EqualTo(new[]
        {
            "dynamics.levelStopLoss.enabled", "dynamics.levelStopLoss.bufferPct", "dynamics.levelStopLoss.maxPct",
            "dynamics.levelStopLoss.ladderMinPct", "dynamics.levelStopLoss.ladder"
        }));
        Assert.That(slot.Dimensions[3].Values.Cast<decimal>(), Is.EqualTo(new[] { 1m, 1.5m, 2m, 2.5m, 3m, 3.5m, 4m }));

        var fixedLadder = slot.Apply(new DynamicsSettings(), [1, 0, 0, 4, 0]);
        Assert.That(fixedLadder.LevelStopLoss!.Ladder, Is.EqualTo(LevelLadder.Fixed));
        Assert.That(fixedLadder.LevelStopLoss.LadderMinPct, Is.EqualTo(ToLevel.LadderMinPct), "no effect with the fixed ladder - kept as in the template");
        var toLevel = slot.Apply(new DynamicsSettings(), [1, 0, 0, 4, 1]);
        Assert.That(toLevel.LevelStopLoss!.LadderMinPct, Is.EqualTo(3m));
        Assert.That(slot.IndicesOf(toLevel), Is.EqualTo(new[] { 1, 0, 0, 4, 1 }));
    }

    [Test]
    public void TheValidator_WantsAveragingOrdersAndASensibleMinimum()
    {
        var context = new DcaValidationContext { IndicatorsAvailable = true };
        Assert.That(Errors(Config()), Is.Empty);
        var noOrders = Config() with { Averaging = Config().Averaging with { Count = 0, MaxActive = 0, Margin = 0m } };
        var issue = DcaConfigValidator.Evaluate(noOrders, 80000m, TestData.BtcRules(), context).Issues.Single(i => i.Message.Contains("braucht mittelwertbildende Orders"));
        Assert.That(issue.Fixes.Single().Apply(noOrders).Dynamics!.LevelStopLoss!.Ladder, Is.EqualTo(LevelLadder.Fixed));
        Assert.That(Errors(Config(settings: ToLevel with { LadderMinPct = 12m })), Has.Some.Contains("Mindestabdeckung der Leiter"));

        List<string> Errors(DcaBotConfig config)
            => DcaConfigValidator.Evaluate(config, 80000m, TestData.BtcRules(), context).Issues
                .Where(i => i.Severity == ValidationSeverity.Error).Select(i => i.Message).ToList();
    }
}
