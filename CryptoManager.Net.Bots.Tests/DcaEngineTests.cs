using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using NUnit.Framework.Interfaces;
using static CryptoManager.Net.Bots.Tests.EngineHarness;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>
/// Scenario tests of ARCHITEKTUR §6.4 (S1, S2, S5-S15) plus rule-11 rejections. Events are fed by hand, no simulator.
/// Every harness created here is additionally checked for S16 (determinism) and S17 (snapshot round-trip after every
/// event) in <see cref="VerifyReplay"/>.
/// </summary>
public class DcaEngineTests
{
    private readonly List<EngineHarness> _harnesses = [];

    private EngineHarness Harness(DcaBotConfig config, SymbolTradingRules? rules = null)
    {
        var harness = new EngineHarness(config, rules);
        _harnesses.Add(harness);
        return harness;
    }

    [TearDown]
    public void VerifyReplay()
    {
        if (TestContext.CurrentContext.Result.Outcome.Status == TestStatus.Passed)
        {
            foreach (var harness in _harnesses)
            {
                harness.VerifyDeterminismAndSnapshots(); // S16 + S17
            }
        }

        _harnesses.Clear();
    }

    private static DcaBotConfig Tv1(Func<DcaBotConfig, DcaBotConfig>? change = null)
        => change == null ? TestData.Tv1() : change(TestData.Tv1());

    /// <summary>Started TV-1 bot with the base order filled at 80 000 (rule 3).</summary>
    private EngineHarness StartedInPosition(DcaBotConfig config, SymbolTradingRules? rules = null)
    {
        var h = Harness(config, rules);
        h.Start(80000m);
        h.FillAtLimit("1-B0r0", 1);
        return h;
    }

    // ================================================================ S1 / S2

    [Test]
    public void S1_Tv1Long_AveragesDownTwice_MovesTheTakeProfit_AndClosesWithNetProfit()
    {
        var h = Harness(TestData.Tv1());

        Assert.That(Actions(h.Start(80000m)), Is.EqualTo(new BotCommand[]
        {
            new EnsureMarketSetup(10m, MarginMode.Isolated, OneWay: true),
            new StatusChanged(BotStatus.Running, null, "Bot gestartet"),
            Limit("1-B0r0", OrderSide.Buy, 80000m, 0.003m)
        }));
        Assert.That(h.Last.OfType<ScheduleTimer>().Single().At, Is.EqualTo(At(2)), "limit timeout 120 s");

        // Rule 3: SL, the ladder (K = 3) and the TP.
        Assert.That(Actions(h.FillAtLimit("1-B0r0", 1)), Is.EqualTo(new BotCommand[]
        {
            new SetPositionStop(PositionStopKind.StopLoss, 73799.8m),
            Limit("1-M1r0", OrderSide.Buy, 78800m, 0.002m),
            Limit("1-M2r0", OrderSide.Buy, 77360m, 0.003m),
            Limit("1-M3r0", OrderSide.Buy, 75632m, 0.004m),
            Limit("1-T0r0", OrderSide.Sell, 80800m, 0.003m, reduceOnly: true)
        }));
        Assert.That(h.Cycle.Phase, Is.EqualTo(CyclePhase.InPosition));
        Assert.That(h.Cycle.AnchorPrice, Is.EqualTo(80000m));
        Assert.That(h.Cycle.MaxWeightedAveragePrice, Is.EqualTo(77684m));

        // Rule 4: every averaging fill moves the TP to the new average (new revision), the SL (max. weighted average) stays.
        h.Price(78800m, 2);
        Assert.That(Actions(h.FillAtLimit("1-M1r0", 2)), Is.EqualTo(new BotCommand[]
        {
            Cancel("1-T0r0"),
            Limit("1-T0r1", OrderSide.Sell, 80315.2m, 0.005m, reduceOnly: true)
        }));
        Assert.That(h.Cycle.AveragePrice, Is.EqualTo(79520m));

        h.Price(77360m, 3);
        Assert.That(Actions(h.FillAtLimit("1-M2r0", 3)), Is.EqualTo(new BotCommand[]
        {
            Cancel("1-T0r1"),
            Limit("1-T0r2", OrderSide.Sell, 79497.1m, 0.008m, reduceOnly: true)
        }));
        Assert.That(h.Cycle.AveragePrice, Is.EqualTo(78710m));

        // Rule 5: TP filled -> remaining MO cancelled, SL removed, cycle result, next cycle starts right away.
        h.Price(79497.1m, 4);
        var closing = Actions(h.FillAtLimit("1-T0r2", 4));
        Assert.That(closing[0], Is.EqualTo(Cancel("1-M3r0")));
        Assert.That(closing[1], Is.EqualTo(new ClearPositionStop(PositionStopKind.StopLoss)));
        var summary = ((CycleClosed)closing[2]).Summary;
        Assert.That(closing[3], Is.EqualTo(Limit("2-B0r0", OrderSide.Buy, 79497.1m, 0.003m)));
        Assert.That(closing, Has.Count.EqualTo(4));

        var fees = 80000m * 0.003m * 0.0002m + 157.6m * 0.0002m + 232.08m * 0.0002m + 0.008m * 79497.1m * 0.0002m;
        Assert.That(summary.Reason, Is.EqualTo(CloseReason.TakeProfit));
        Assert.That(summary.RealizedGross, Is.EqualTo(6.2968m), "0.008 × (79 497.1 − 78 710)");
        Assert.That(summary.Fees, Is.EqualTo(fees));
        Assert.That(summary.NetPnl, Is.EqualTo(6.2968m - fees));
        Assert.That(summary.AveragingOrdersFilled, Is.EqualTo(2));
        Assert.That(summary.MaxPositionQuantity, Is.EqualTo(0.008m));
        Assert.That(summary.AverageEntryPrice, Is.EqualTo(78710m));
        Assert.That(summary.PositionLeftOpen, Is.False);

        Assert.That(h.State.Totals.CyclesClosed, Is.EqualTo(1));
        Assert.That(h.State.Totals.CyclesWon, Is.EqualTo(1));
        Assert.That(h.State.Totals.RealizedPnl, Is.EqualTo(summary.NetPnl));
        Assert.That(h.Cycle.Number, Is.EqualTo(2));
    }

    [Test]
    public void S2_Tv1Short_IsMirrored()
    {
        var h = Harness(TestData.Tv1(TradeDirection.Short));

        Assert.That(Actions(h.Start(80000m)).Last(), Is.EqualTo(Limit("1-B0r0", OrderSide.Sell, 80000m, 0.003m)));
        Assert.That(Actions(h.FillAtLimit("1-B0r0", 1)), Is.EqualTo(new BotCommand[]
        {
            new SetPositionStop(PositionStopKind.StopLoss, 86514.9m),
            Limit("1-M1r0", OrderSide.Sell, 81200m, 0.001m),
            Limit("1-M2r0", OrderSide.Sell, 82640m, 0.002m),
            Limit("1-M3r0", OrderSide.Sell, 84368m, 0.004m),
            Limit("1-T0r0", OrderSide.Buy, 79200m, 0.003m, reduceOnly: true)
        }));

        Assert.That(Actions(h.FillAtLimit("1-M1r0", 2)).Last(), Is.EqualTo(Limit("1-T0r1", OrderSide.Buy, 79497m, 0.004m, reduceOnly: true)));
        Assert.That(Actions(h.FillAtLimit("1-M2r0", 3)).Last(), Is.EqualTo(Limit("1-T0r2", OrderSide.Buy, 80269.2m, 0.006m, reduceOnly: true)));
        Assert.That(h.Cycle.AveragePrice, Is.EqualTo(81080m));

        h.Price(80269.2m, 4);
        var summary = Actions(h.FillAtLimit("1-T0r2", 4)).OfType<CycleClosed>().Single().Summary;
        Assert.That(summary.RealizedGross, Is.EqualTo(4.8648m), "Short: 0.006 × (81 080 − 80 269.2)");
        Assert.That(summary.NetPnl, Is.GreaterThan(0));
    }

    [Test]
    public void CycleCooldown_DelaysTheNextBaseOrder_UntilThePriceAfterTheWait()
    {
        var h = StartedInPosition(Tv1(c => c with { CycleCooldownSeconds = 300 }));

        h.Price(80800m, 4);
        Assert.That(Actions(h.FillAtLimit("1-T0r0", 4)).OfType<PlaceOrder>(), Is.Empty, "no base order right after the TP");
        Assert.That(h.State.NextCycleAllowedAt, Is.EqualTo(At(9)), "TP at minute 4 + 300 s");

        Assert.That(Actions(h.Price(80000m, 8.99)), Is.Empty, "still waiting");
        Assert.That(Actions(h.Price(80000m, 9)), Is.EqualTo(new BotCommand[] { Limit("2-B0r0", OrderSide.Buy, 80000m, 0.003m) }));
    }

    // ================================================================ S5 stop loss (rule 6)

    [Test]
    public void S5_NativeStopLoss_ClosesTheCycle_AndStopsTheBot()
    {
        var h = StartedInPosition(TestData.Tv1());
        h.FillAtLimit("1-M1r0", 2);
        h.FillAtLimit("1-M2r0", 3);
        h.FillAtLimit("1-M3r0", 4);
        Assert.That(h.Cycle.PositionQuantity, Is.EqualTo(0.012m));
        Assert.That(h.Cycle.AveragePrice, Is.EqualTo(77684m));
        var feesBefore = h.Cycle.Fees;

        var slFee = 0.012m * 73799.8m * 0.00055m;
        var actions = Actions(h.Send(new PositionChangedExternally(At(5), 0m, null, ExternalChangeReason.StopLoss, 73799.8m, slFee)));

        Assert.That(actions[0], Is.EqualTo(Cancel("1-T0r3")), "only the working TP is left to cancel");
        Assert.That(actions.OfType<ClearPositionStop>(), Is.Empty, "the triggered native SL no longer exists");
        var summary = actions.OfType<CycleClosed>().Single().Summary;
        Assert.That(summary.Reason, Is.EqualTo(CloseReason.StopLoss));
        Assert.That(summary.RealizedGross, Is.EqualTo(0.012m * (73799.8m - 77684m)));
        Assert.That(summary.NetPnl, Is.EqualTo(summary.RealizedGross - feesBefore - slFee));
        Assert.That(actions.Last(), Is.EqualTo(new StatusChanged(BotStatus.Stopped, BotStopReason.StopLoss, "Stop Loss ausgelöst – Bot gestoppt")));
        Assert.That(h.State.Cycle, Is.Null);
        Assert.That(h.State.Totals.CyclesWon, Is.Zero);
    }

    [Test]
    public void S5_StopLossWithNewCycle_KeepsTheBotRunning()
    {
        var h = StartedInPosition(Tv1(c => c with { StopLoss = c.StopLoss with { AfterHit = AfterStopLossAction.NewCycle } }));
        h.Price(73799.8m, 5);

        var actions = Actions(h.Send(new PositionChangedExternally(At(5), 0m, null, ExternalChangeReason.StopLoss, 73799.8m, 0m)));

        Assert.That(actions.OfType<StatusChanged>(), Is.Empty);
        Assert.That(h.State.Status, Is.EqualTo(BotStatus.Running));
        Assert.That(actions.Last(), Is.EqualTo(Limit("2-B0r0", OrderSide.Buy, 73799.8m, 0.003m)));
    }

    // ================================================================ S6 trailing take profit

    [Test]
    public void S6_TrailingTakeProfit_ArmsAtTheActivation_FollowsTheHigh_AndClosesOnTheRetracement()
    {
        var h = StartedInPosition(Tv1(c => c with
        {
            TakeProfit = c.TakeProfit with { Mode = TakeProfitMode.Trailing, TrailingActivationPct = 1m, TrailingDeviationPct = 0.3m }
        }));
        Assert.That(h.All.OfType<PlaceOrder>().Where(p => p.Ref.Role == OrderRole.TakeProfit), Is.Empty, "trailing TP is engine-managed");
        Assert.That(h.Cycle.TakeProfitPrice, Is.EqualTo(80800m), "activation = 80 000 × 1.01");

        Assert.That(Actions(h.Price(80700m, 2)), Is.Empty);
        Assert.That(Actions(h.Price(80800m, 3)), Is.Empty);
        Assert.That(h.Cycle.TrailingTakeProfitArmed, Is.True);
        Assert.That(Actions(h.Price(81500m, 4)), Is.Empty);
        Assert.That(Actions(h.Price(81300m, 5)), Is.Empty, "81 300 is above 81 500 × 0.997 = 81 255.5");

        var actions = Actions(h.Price(81250m, 6));
        Assert.That(actions.Take(3), Is.EqualTo(new BotCommand[] { Cancel("1-M1r0"), Cancel("1-M2r0"), Cancel("1-M3r0") }));
        Assert.That(actions.Last(), Is.EqualTo(new ClosePosition(OrderRef.Parse("1-C0r0"), OrderSide.Sell, 0.003m, CloseReason.TrailingTakeProfit)));
        Assert.That(h.Cycle.Phase, Is.EqualTo(CyclePhase.Closing));

        var summary = Actions(h.Fill("1-C0r0", 0.003m, 81250m, 6, maker: false)).OfType<CycleClosed>().Single().Summary;
        Assert.That(summary.Reason, Is.EqualTo(CloseReason.TrailingTakeProfit));
        Assert.That(summary.RealizedGross, Is.EqualTo(3.75m));
    }

    // ================================================================ S7 trailing stop loss

    [Test]
    public void S7_TrailingStopLoss_OnlyMovesForward_AndCancelsAveragingOrdersBehindIt()
    {
        var h = StartedInPosition(Tv1(c => c with { StopLoss = c.StopLoss with { Mode = StopLossMode.Trailing } }));
        Assert.That(h.Cycle.StopLossPrice, Is.EqualTo(73799.8m), "starts as the regular stop loss");

        Assert.That(Actions(h.Price(80500m, 2)), Is.EqualTo(new BotCommand[]
        {
            new SetPositionStop(PositionStopKind.StopLoss, 76475m),
            Cancel("1-M3r0")
        }), "80 500 × 0.95 = 76 475 - MO 3 at 75 632 can never fill");

        Assert.That(Actions(h.Price(80200m, 3)), Is.Empty, "never backwards");
        Assert.That(Actions(h.Price(81000m, 4)), Is.EqualTo(new BotCommand[] { new SetPositionStop(PositionStopKind.StopLoss, 76950m) }));
        Assert.That(Actions(h.Price(81500m, 5)), Is.EqualTo(new BotCommand[]
        {
            new SetPositionStop(PositionStopKind.StopLoss, 77425m),
            Cancel("1-M2r0")
        }));

        Assert.That(h.Cycle.Ladder.Select(l => l.Status),
            Is.EqualTo(new[] { LadderLevelStatus.Placed, LadderLevelStatus.Skipped, LadderLevelStatus.Skipped }));
    }

    // ================================================================ S8 pump/dump

    [Test]
    public void S8_PumpDump_BlocksTheStart_JournalsOnce_AndReleasesAfterTheCooldown()
    {
        var h = Harness(TestData.Tv1());
        for (var minute = 1; minute <= 15; minute++)
        {
            h.Candle(minute, 80000m);
        }

        h.Candle(16, 77500m); // −3.125 % in 15 min

        var start = h.Start(77500m, 16);
        Assert.That(Actions(start).OfType<PlaceOrder>(), Is.Empty);
        Assert.That(Journals(start, BotJournalEventType.GateBlocked), Has.Count.EqualTo(1));

        h.Price(77500m, 16.5);
        for (var minute = 17; minute <= 31; minute++)
        {
            h.Candle(minute, 77500m);
        }

        // The dump stays in the 15-minute window until minute 30 -> cooldown until minute 30 + 30.
        Assert.That(h.State.Gates.BlockedUntil, Is.EqualTo(At(60)));
        Assert.That(Actions(h.Price(77500m, 59.9)).OfType<PlaceOrder>(), Is.Empty);

        var released = h.Price(77500m, 60);
        Assert.That(Actions(released).Single(), Is.EqualTo(Limit("1-B0r0", OrderSide.Buy, 77500m, 0.003m)));
        Assert.That(Journals(h.All, BotJournalEventType.GateBlocked), Has.Count.EqualTo(1), "blocked state journaled once, not per tick");
        Assert.That(Journals(h.All, BotJournalEventType.GateOpened), Has.Count.EqualTo(1));
    }

    // ================================================================ S9 min/max price

    [Test]
    public void S9_PriceRange_BlocksTheStartAboveMax_AndSkipsAveragingOrdersBelowMin()
    {
        var h = Harness(Tv1(c => c with
        {
            Risk = c.Risk with { MinPrice = 76000m, MaxPrice = 79000m, PumpDump = c.Risk.PumpDump with { Enabled = false } }
        }));

        Assert.That(Actions(h.Start(80000m)).OfType<PlaceOrder>(), Is.Empty);
        Assert.That(Journals(h.Last, BotJournalEventType.GateBlocked).Single().Trace.Message, Does.Contain("Max. Preis"));

        Assert.That(Actions(h.Price(78900m, 1)).Single(), Is.EqualTo(Limit("1-B0r0", OrderSide.Buy, 78900m, 0.003m)));

        var fill = h.FillAtLimit("1-B0r0", 2);
        var placedLevels = Actions(fill).OfType<PlaceOrder>().Where(p => p.Ref.Role == OrderRole.Averaging).Select(p => p.Price);
        Assert.That(placedLevels, Is.EqualTo(new decimal?[] { 77716.5m, 76296.3m }), "MO 3 at 74 592 lies below the min. price");
        Assert.That(Journals(fill, BotJournalEventType.AveragingOrderSkipped).Single().Trace.Message, Does.Contain("MO 3"));
        Assert.That(h.Cycle.Ladder[2].Status, Is.EqualTo(LadderLevelStatus.Skipped));
    }

    // ================================================================ S10 / S11 targets (rule 7)

    [Test]
    public void S10_ProfitTargetReachedUnrealized_ClosesThePosition_AndStopsTheBot()
    {
        var h = StartedInPosition(Tv1(c => c with { Risk = c.Risk with { TotalProfitTarget = new ThresholdSetting { Value = 2m, Unit = ThresholdUnit.Usdt } } }));

        Assert.That(Actions(h.Price(80600m, 2)), Is.Empty, "0.003 × 600 − 0.048 fee = 1.752 < 2");

        var actions = Actions(h.Price(80700m, 3));
        Assert.That(actions, Is.EqualTo(new BotCommand[]
        {
            Cancel("1-M1r0"), Cancel("1-M2r0"), Cancel("1-M3r0"), Cancel("1-T0r0"),
            new ClosePosition(OrderRef.Parse("1-C0r0"), OrderSide.Sell, 0.003m, CloseReason.ProfitTarget),
            new StatusChanged(BotStatus.Stopping, null, "Ziel Gesamtgewinn erreicht – Bot wird gestoppt")
        }));

        var closed = Actions(h.Fill("1-C0r0", 0.003m, 80700m, 3, maker: false));
        Assert.That(closed[0], Is.EqualTo(new ClearPositionStop(PositionStopKind.StopLoss)));
        Assert.That(((CycleClosed)closed[1]).Summary.Reason, Is.EqualTo(CloseReason.ProfitTarget));
        Assert.That(closed[2], Is.EqualTo(new StatusChanged(BotStatus.Stopped, BotStopReason.ProfitTarget, "Ziel Gesamtgewinn erreicht – Bot gestoppt")));
        Assert.That(closed, Has.Count.EqualTo(3), "no new cycle");
    }

    [Test]
    public void S11_MaxLoss_ClosesThePosition_AndStopsTheBot()
    {
        var h = StartedInPosition(Tv1(c => c with { Risk = c.Risk with { MaxTotalLoss = new ThresholdSetting { Value = 1m, Unit = ThresholdUnit.PercentOfMargin } } }));

        // 1 % of 100 USDT margin = 1 USDT; 0.003 × −400 − 0.048 = −1.248.
        var actions = Actions(h.Price(79600m, 2));
        Assert.That(actions.OfType<ClosePosition>().Single().Reason, Is.EqualTo(CloseReason.MaxLoss));

        h.Fill("1-C0r0", 0.003m, 79600m, 2, maker: false);
        Assert.That(h.State.Status, Is.EqualTo(BotStatus.Stopped));
        Assert.That(h.State.StopReason, Is.EqualTo(BotStopReason.MaxLoss));
    }

    // ================================================================ S12 reinvest

    [Test]
    public void S12_Reinvest_ScalesTheMarginsOfTheNextCycle()
    {
        var fineRules = TestData.BtcRules() with { QtyStep = 0.000001m, MinQty = 0.000001m };
        var h = StartedInPosition(Tv1(c => c with { Risk = c.Risk with { ReinvestProfit = true } }), fineRules);
        Assert.That(h.Order("1-B0r0").Quantity, Is.EqualTo(0.003125m));

        h.Price(80800m, 2);
        var actions = Actions(h.FillAtLimit("1-T0r0", 2));

        // Net of cycle 1: 0.003125 × 800 − 0.05 − 0.0505 = 2.3995 -> scale (100 + 2.3995) / 100.
        Assert.That(h.State.Totals.RealizedPnl, Is.EqualTo(2.3995m));
        Assert.That(h.Cycle.MarginScale, Is.EqualTo(1.023995m));
        Assert.That(actions.Last(), Is.EqualTo(Limit("2-B0r0", OrderSide.Buy, 80800m, 0.003168m)), "25 × 1.023995 × 10 / 80 800");

        var fill = Actions(h.FillAtLimit("2-B0r0", 3));
        Assert.That(fill.OfType<PlaceOrder>().First(p => p.Ref.Role == OrderRole.Averaging),
            Is.EqualTo(Limit("2-M1r0", OrderSide.Buy, 79588m, 0.002031m)), "averaging margins are scaled too");
    }

    // ================================================================ S13 config change (rule 10)

    [Test]
    public void S13_ConfigChange_TakeProfitAppliesNow_LadderFromTheNextCycle()
    {
        var h = StartedInPosition(TestData.Tv1());
        var changed = TestData.Tv1() with
        {
            TakeProfit = TestData.Tv1().TakeProfit with { Pct = 1.5m },
            Averaging = TestData.Tv1().Averaging with { StepPct = 2m }
        };

        var actions = Actions(h.Send(new ConfigChangeRequested(At(2), changed)));
        Assert.That(actions, Is.EqualTo(new BotCommand[]
        {
            Cancel("1-T0r0"),
            Limit("1-T0r1", OrderSide.Sell, 81200m, 0.003m, reduceOnly: true)
        }), "TP moves immediately, the resting MOs stay");
        Assert.That(h.State.Config.TakeProfit.Pct, Is.EqualTo(1.5m));
        Assert.That(h.State.Config.Averaging.StepPct, Is.EqualTo(1.5m));
        Assert.That(h.State.PendingConfig!.Averaging.StepPct, Is.EqualTo(2m));

        h.Price(81200m, 3);
        var nextCycle = h.FillAtLimit("1-T0r1", 3);
        Assert.That(Journals(nextCycle, BotJournalEventType.ConfigApplied), Has.Count.EqualTo(1));
        Assert.That(h.State.PendingConfig, Is.Null);

        var ladder = Actions(h.FillAtLimit("2-B0r0", 4)).OfType<PlaceOrder>().First(p => p.Ref.Role == OrderRole.Averaging);
        Assert.That(ladder.Price, Is.EqualTo(79576m), "81 200 × (1 − 2 %)");
    }

    [Test]
    public void S13_IdentityChanges_AreRejected()
    {
        var h = StartedInPosition(TestData.Tv1());
        var actions = h.Send(new ConfigChangeRequested(At(2), TestData.Tv1() with { Symbol = "ETHUSDT" }));

        Assert.That(Actions(actions), Is.Empty);
        Assert.That(Journals(actions, BotJournalEventType.ConfigChangeRejected), Has.Count.EqualTo(1));
        Assert.That(h.State.Config.Symbol, Is.EqualTo("BTCUSDT"));
    }

    // ================================================================ S14 partial fills / base timeout (rule 2)

    [Test]
    public void S14_PartialBaseFill_ThenTimeout_ContinuesWithTheFilledQuantity()
    {
        var h = Harness(TestData.Tv1());
        h.Start(80000m);

        Assert.That(Actions(h.Fill("1-B0r0", 0.001m, 80000m, 1)), Is.Empty, "partial base fill: wait");
        Assert.That(h.Cycle.Phase, Is.EqualTo(CyclePhase.BaseOrderPending));

        // Timeout (120 s): 0.001 ≥ min qty -> cancel the rest and run the cycle with 0.001.
        var timeout = Actions(h.Price(80010m, 2.5));
        Assert.That(timeout[0], Is.EqualTo(Cancel("1-B0r0")));
        Assert.That(timeout[1], Is.EqualTo(new SetPositionStop(PositionStopKind.StopLoss, 73359.8m)), "A_max = (80 + 692.208) / 0.010 = 77 220.8");
        Assert.That(timeout.Last(), Is.EqualTo(Limit("1-T0r0", OrderSide.Sell, 80800m, 0.001m, reduceOnly: true)));

        // Averaging order filled in two steps (cumulative fill states).
        Assert.That(Actions(h.Fill("1-M1r0", 0.001m, 78800m, 3)), Is.EqualTo(new BotCommand[]
        {
            Cancel("1-T0r0"),
            Limit("1-T0r1", OrderSide.Sell, 80194m, 0.002m, reduceOnly: true)
        }));
        Assert.That(h.Cycle.Ladder[0].Status, Is.EqualTo(LadderLevelStatus.Placed));

        Assert.That(Actions(h.Fill("1-M1r0", 0.002m, 78800m, 4)), Is.EqualTo(new BotCommand[]
        {
            Cancel("1-T0r1"),
            Limit("1-T0r2", OrderSide.Sell, 79992m, 0.003m, reduceOnly: true)
        }));
        Assert.That(h.Cycle.Ladder[0].Status, Is.EqualTo(LadderLevelStatus.Filled));
        Assert.That(h.Cycle.AveragingOrdersFilled, Is.EqualTo(1));

        Assert.That(h.Fill("1-M1r0", 0.002m, 78800m, 5), Is.Empty, "the same cumulative state again changes nothing");
        Assert.That(h.Cycle.PositionQuantity, Is.EqualTo(0.003m));
    }

    [Test]
    public void S14_UnfilledBaseOrder_IsRepricedThreeTimes_ThenPlacedAtMarket()
    {
        var h = Harness(TestData.Tv1());
        h.Start(80000m);

        double now = 0;
        for (var revision = 0; revision < 3; revision++)
        {
            now += 2.5;
            Assert.That(Actions(h.Price(80100m + revision, now)), Is.EqualTo(new BotCommand[] { Cancel($"1-B0r{revision}") }), "timeout -> cancel first");
            now += 0.1;
            Assert.That(Actions(h.Cancelled($"1-B0r{revision}", now)).Single(),
                Is.EqualTo(Limit($"1-B0r{revision + 1}", OrderSide.Buy, 80100m + revision, 0.003m)), "re-priced only after the cancel is confirmed");
        }

        now += 2.5;
        h.Price(80200m, now);
        Assert.That(Actions(h.Cancelled("1-B0r3", now + 0.1)).Single(),
            Is.EqualTo(new PlaceOrder(OrderRef.Parse("1-B0r4"), OrderSide.Buy, OrderKind.Market, null, 0.003m, false)));
        Assert.That(h.Cycle.BaseReprices, Is.EqualTo(3));
    }

    // ================================================================ S15 stop (rule 9)

    [Test]
    public void S15_StopKeepPosition_CancelsOrders_ButLeavesPositionAndStopLoss()
    {
        var h = StartedInPosition(TestData.Tv1());
        h.FillAtLimit("1-M1r0", 2);

        var actions = Actions(h.Send(new StopRequested(At(3), StopMode.KeepPosition)));

        Assert.That(actions.OfType<CancelOrder>().Select(c => c.Ref.ToString()), Is.EqualTo(new[] { "1-M2r0", "1-M3r0", "1-T0r1" }));
        Assert.That(actions.OfType<ClosePosition>(), Is.Empty);
        Assert.That(actions.OfType<ClearPositionStop>(), Is.Empty, "the native SL keeps protecting the position");
        Assert.That(actions.OfType<CycleClosed>().Single().Summary.PositionLeftOpen, Is.True);
        Assert.That(actions.Last(), Is.EqualTo(new StatusChanged(BotStatus.Stopped, BotStopReason.BotStop, "Bot gestoppt – die Position bleibt bestehen")));
        Assert.That(h.State.Cycle, Is.Null);
    }

    [Test]
    public void S15_StopClosePosition_ClosesAtMarket_ThenStops()
    {
        var h = StartedInPosition(TestData.Tv1());
        h.FillAtLimit("1-M1r0", 2);

        var actions = Actions(h.Send(new StopRequested(At(3), StopMode.ClosePosition)));
        Assert.That(actions, Is.EqualTo(new BotCommand[]
        {
            Cancel("1-M2r0"), Cancel("1-M3r0"), Cancel("1-T0r1"),
            new ClosePosition(OrderRef.Parse("1-C0r0"), OrderSide.Sell, 0.005m, CloseReason.BotStop),
            new StatusChanged(BotStatus.Stopping, null, "Bot wird gestoppt – die Position wird geschlossen")
        }));

        var closed = Actions(h.Fill("1-C0r0", 0.005m, 79000m, 3, maker: false));
        Assert.That(closed[0], Is.EqualTo(new ClearPositionStop(PositionStopKind.StopLoss)));
        Assert.That(((CycleClosed)closed[1]).Summary.Reason, Is.EqualTo(CloseReason.BotStop));
        Assert.That(closed[2], Is.EqualTo(new StatusChanged(BotStatus.Stopped, BotStopReason.BotStop, "Bot gestoppt")));
    }

    // ================================================================ rule 11 rejections

    [Test]
    public void Rule11_RejectedBaseOrder_IsRetriedOnTheNextCandle_ThenTheBotErrors()
    {
        var h = Harness(TestData.Tv1());
        h.Start(80000m);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            Assert.That(Actions(h.Rejected($"1-B0r{attempt}", attempt + 0.5)), Is.Empty);
            Assert.That(Actions(h.Candle(attempt + 1, 80000m)).Single(), Is.EqualTo(Limit($"1-B0r{attempt + 1}", OrderSide.Buy, 80000m, 0.003m)));
        }

        var final = Actions(h.Rejected("1-B0r3", 3.5));
        Assert.That(final.Single(), Is.InstanceOf<StatusChanged>().And.Property(nameof(StatusChanged.Status)).EqualTo(BotStatus.Error));
        Assert.That(h.State.Cycle, Is.Null, "nothing filled - nothing left to manage");
        Assert.That(Actions(h.Candle(5, 80000m)), Is.Empty, "no new entries in Error");
    }

    [Test]
    public void Rule11_RejectedAveragingOrder_IsSkipped_AndTheNextOneMovesUp()
    {
        var h = StartedInPosition(Tv1(c => c with { Averaging = c.Averaging with { MaxActive = 1 } }));
        Assert.That(h.All.OfType<PlaceOrder>().Count(p => p.Ref.Role == OrderRole.Averaging), Is.EqualTo(1));

        var actions = Actions(h.Rejected("1-M1r0", 2));

        Assert.That(actions.Single(), Is.EqualTo(Limit("1-M2r0", OrderSide.Buy, 77360m, 0.003m)));
        Assert.That(h.Cycle.Ladder[0].Status, Is.EqualTo(LadderLevelStatus.Skipped));
    }

    [Test]
    public void Rule11_RejectedTakeProfit_IsPlacedAgainOnTheNextPrice()
    {
        var h = StartedInPosition(TestData.Tv1());

        Assert.That(Actions(h.Rejected("1-T0r0", 2)), Is.Empty);
        Assert.That(Actions(h.Price(80100m, 3)).Single(), Is.EqualTo(Limit("1-T0r1", OrderSide.Sell, 80800m, 0.003m, reduceOnly: true)));
        Assert.That(Actions(h.Price(80200m, 4)), Is.Empty, "placed once, not on every tick");
    }

    // ================================================================ more rules

    [Test]
    public void K1_NextAveragingOrderIsPlacedOnlyAfterThePreviousFilled()
    {
        var h = StartedInPosition(Tv1(c => c with { Averaging = c.Averaging with { MaxActive = 1 } }));

        var actions = Actions(h.FillAtLimit("1-M1r0", 2));

        Assert.That(actions, Is.EqualTo(new BotCommand[]
        {
            Cancel("1-T0r0"),
            Limit("1-T0r1", OrderSide.Sell, 80315.2m, 0.005m, reduceOnly: true),
            Limit("1-M2r0", OrderSide.Buy, 77360m, 0.003m)
        }));
    }

    [Test]
    public void MarketTakeProfit_UsesANativePositionStop()
    {
        var h = StartedInPosition(Tv1(c => c with { TakeProfit = c.TakeProfit with { OrderType = DcaOrderType.Market } }));
        Assert.That(h.All.OfType<SetPositionStop>().Where(s => s.Kind == PositionStopKind.TakeProfit).Select(s => s.TriggerPrice), Is.EqualTo(new[] { 80800m }));
        Assert.That(h.All.OfType<PlaceOrder>().Where(p => p.Ref.Role == OrderRole.TakeProfit), Is.Empty);

        Assert.That(Actions(h.FillAtLimit("1-M1r0", 2)), Is.EqualTo(new BotCommand[] { new SetPositionStop(PositionStopKind.TakeProfit, 80315.2m) }));

        var closed = Actions(h.Send(new PositionChangedExternally(At(3), 0m, null, ExternalChangeReason.TakeProfit, 80315.2m, 0m)));
        Assert.That(closed.OfType<ClearPositionStop>().Select(c => c.Kind), Is.EqualTo(new[] { PositionStopKind.StopLoss }),
            "the triggered TP stop is gone, the SL must be removed");
        Assert.That(closed.OfType<CycleClosed>().Single().Summary.Reason, Is.EqualTo(CloseReason.TakeProfit));
    }

    [Test]
    public void StopLossRelativeToAverage_MovesWithAveragingFills()
    {
        var h = StartedInPosition(Tv1(c => c with { StopLoss = c.StopLoss with { Reference = StopLossReference.AveragePrice } }));
        Assert.That(h.Cycle.StopLossPrice, Is.EqualTo(76000m));

        Assert.That(Actions(h.FillAtLimit("1-M1r0", 2)).OfType<SetPositionStop>().Single(),
            Is.EqualTo(new SetPositionStop(PositionStopKind.StopLoss, 75544m)));
    }

    [Test]
    public void Rule8_Liquidation_StopsTheBot()
    {
        var h = StartedInPosition(TestData.Tv1());

        var actions = Actions(h.Send(new PositionChangedExternally(At(2), 0m, null, ExternalChangeReason.Liquidation, 72361.8m, 0m)));

        Assert.That(actions.OfType<ClearPositionStop>(), Is.Empty);
        Assert.That(actions.OfType<CycleClosed>().Single().Summary.Reason, Is.EqualTo(CloseReason.Liquidation));
        Assert.That(h.State.Status, Is.EqualTo(BotStatus.Stopped));
        Assert.That(h.State.StopReason, Is.EqualTo(BotStopReason.Liquidation));
    }

    [Test]
    public void ManualCloseOutsideTheBot_PausesTheBot()
    {
        var h = StartedInPosition(TestData.Tv1());

        h.Send(new PositionChangedExternally(At(2), 0m, null, ExternalChangeReason.Manual, 80100m, 0m));

        Assert.That(h.State.Status, Is.EqualTo(BotStatus.Paused));
        Assert.That(h.State.Cycle, Is.Null);
    }

    [Test]
    public void PauseAndResume_OnlyAffectNewCycles()
    {
        var h = StartedInPosition(TestData.Tv1());
        h.Send(new PauseRequested(At(2)));
        Assert.That(h.State.Status, Is.EqualTo(BotStatus.Paused));

        h.Price(80800m, 3);
        var tp = Actions(h.FillAtLimit("1-T0r0", 3));
        Assert.That(tp.OfType<CycleClosed>().Count(), Is.EqualTo(1), "the running cycle is still managed");
        Assert.That(tp.OfType<PlaceOrder>(), Is.Empty, "no new cycle while paused");

        var resumed = Actions(h.Send(new ResumeRequested(At(4))));
        Assert.That(resumed.Last(), Is.EqualTo(Limit("2-B0r0", OrderSide.Buy, 80800m, 0.003m)));
    }

    [Test]
    public void Funding_IsPartOfTheCycleResult()
    {
        var h = StartedInPosition(TestData.Tv1());
        h.Send(new FundingApplied(At(2), -0.5m));
        h.Price(80800m, 3);

        var summary = Actions(h.FillAtLimit("1-T0r0", 3)).OfType<CycleClosed>().Single().Summary;

        Assert.That(summary.Funding, Is.EqualTo(-0.5m));
        Assert.That(summary.NetPnl, Is.EqualTo(summary.RealizedGross - summary.Fees - 0.5m));
    }

    [Test]
    public void EventsBeforeStartOrAfterStop_DoNotTrade()
    {
        var h = Harness(TestData.Tv1());
        Assert.That(Actions(h.Price(80000m, 0)), Is.Empty, "draft");

        h.Start(80000m, 1);
        var again = h.Start(80000m, 2);
        Assert.That(Actions(again), Is.Empty);
        Assert.That(Journals(again, BotJournalEventType.UnexpectedEvent), Has.Count.EqualTo(1));

        h.Send(new StopRequested(At(3), StopMode.ClosePosition));
        Assert.That(h.State.Status, Is.EqualTo(BotStatus.Stopped), "no position yet - stopped immediately");
        Assert.That(Actions(h.Price(79000m, 4)), Is.Empty);
    }
}
