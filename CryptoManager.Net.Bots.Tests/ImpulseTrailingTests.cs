using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Parameters;
using NUnit.Framework.Interfaces;
using static CryptoManager.Net.Bots.Tests.EngineHarness;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>
/// Impulse trailing at the take profit (DCA-17, ARCHITEKTUR §9.7 B, tests §9.7 E): TP off the book during an impulse
/// near it, the ride from the TP with the floor stop, the exits. Every harness is also checked for S16/S17.
/// </summary>
public class ImpulseTrailingTests
{
    private readonly List<EngineHarness> _harnesses = [];

    [TearDown]
    public void VerifyReplay()
    {
        if (TestContext.CurrentContext.Result.Outcome.Status == TestStatus.Passed)
        {
            foreach (var harness in _harnesses)
            {
                harness.VerifyDeterminismAndSnapshots(); // S16 + S17 (§9.7 E 7)
            }
        }

        _harnesses.Clear();
    }

    private EngineHarness Harness(DcaBotConfig config)
    {
        var harness = new EngineHarness(config);
        _harnesses.Add(harness);
        return harness;
    }

    /// <summary>TV-1 (Long, anchor 80 000, TP 1 % = 80 800, three MOs) with an impulse of ≥ 1 % in 3 minutes, over below
    /// 0.3 %, zone from half the way, 0.5 % pullback, floor 0.3 % under the TP.</summary>
    private static DcaBotConfig WithImpulse(DcaBotConfig? config = null, int? maxRide = null)
        => (config ?? TestData.Tv1()) with
        {
            Dynamics = new DynamicsSettings
            {
                ImpulseTrailing = new ImpulseTrailingSettings
                {
                    WindowMinutes = 3, RisePct = 1m, FadePct = 0.3m, ApproachPct = 50m, DeviationPct = 0.5m, FloorBufferPct = 0.3m, MaxRideMinutes = maxRide
                }
            }
        };

    private static PlaceOrder TakeProfit(string orderRef) => Limit(orderRef, OrderSide.Sell, 80800m, 0.003m, reduceOnly: true);

    /// <summary>Started, base filled at 80 000 (minute 1) - TP 1-T0r0 at 80 800 and the three MOs on the book.</summary>
    private EngineHarness InPosition(DcaBotConfig config)
    {
        var h = Harness(config);
        h.Start(80000m);
        h.FillAtLimit("1-B0r0", 1);
        return h;
    }

    /// <summary>79 600 → 79 700 → 79 900 → 80 500: +1.13 % in 3 minutes at minute 5, past half the way to the TP.</summary>
    private static IReadOnlyList<BotCommand> RunUpToTheZone(EngineHarness h)
    {
        h.Candle(2, 79600m);
        h.Candle(3, 79700m);
        h.Candle(4, 79900m);
        return h.Candle(5, 80500m);
    }

    // ================================================================ §9.7 E 1: no impulse

    [Test]
    public void WithoutAnImpulse_TheTakeProfitWorksAsAlways()
    {
        var plain = InPosition(TestData.Tv1());
        var dynamic = InPosition(WithImpulse());
        foreach (var h in new[] { plain, dynamic })
        {
            // A slow rise: 0.6 % in three minutes, never an impulse.
            h.Candle(2, 80100m);
            h.Candle(3, 80250m);
            h.Candle(4, 80400m);
            h.Candle(5, 80600m);
            h.Price(80800m, 5.5);
            h.FillAtLimit("1-T0r0", 5.5);
        }

        Assert.That(DcaBotStateSerializer.Serialize(Actions(dynamic.All)), Is.EqualTo(DcaBotStateSerializer.Serialize(Actions(plain.All))));
        Assert.That(dynamic.All.OfType<CycleClosed>().Single().Summary, Is.EqualTo(plain.All.OfType<CycleClosed>().Single().Summary));
        Assert.That(dynamic.All.OfType<CycleClosed>().Single().Summary.ImpulseExit, Is.Null);
    }

    // ================================================================ §9.7 E 2: the ride

    [Test]
    public void AnImpulseAtTheTakeProfit_RidesAndExitsOnThePullback_WithMoreProfit()
    {
        var h = InPosition(WithImpulse());

        var watching = RunUpToTheZone(h);
        Assert.That(Actions(watching), Is.EqualTo(new BotCommand[] { Cancel("1-T0r0") }), "the limit would fill at the first touch");
        Assert.That(Journals(watching, BotJournalEventType.ImpulseWatching).Single().Trace.Message,
            Is.EqualTo("Impuls erkannt (Anstieg ≥ 1 % in 3 min) – Take Profit 80800 aus dem Buch, der Bot wartet auf den TP."));
        h.Cancelled("1-T0r0", 5);

        // The TP reached: the MOs go, the floor stop replaces the stop loss (80 800 − 0.3 % = 80 557.6).
        var ride = h.Price(80810m, 5.3);
        Assert.That(Actions(ride), Is.EqualTo(new BotCommand[]
        {
            Cancel("1-M1r0"), Cancel("1-M2r0"), Cancel("1-M3r0"),
            new SetPositionStop(PositionStopKind.StopLoss, 80557.6m)
        }));
        Assert.That(Journals(ride, BotJournalEventType.ImpulseRideStarted).Single().Trace.Message,
            Is.EqualTo("Take Profit 80800 im Impuls erreicht – der Bot folgt dem Kurs, Boden-Stop bei 80557.6. MO 1, 2, 3 entfallen."));
        Assert.That(h.Cycle.TakeProfitPhase, Is.EqualTo(TakeProfitPhase.Riding));

        // Up to 81 500: the exit lies 0.5 % below, at 81 092.5; the impulse still runs at the candle close.
        Assert.That(Actions(h.Price(81500m, 5.6)), Is.Empty);
        Assert.That(Actions(h.Candle(6, 81400m)), Is.Empty);
        var exit = h.Price(81080m, 6.3);
        Assert.That(Actions(exit), Is.EqualTo(new BotCommand[] { new ClosePosition(OrderRef.Parse("1-C0r0"), OrderSide.Sell, 0.003m, CloseReason.ImpulseTrailing) }));
        Assert.That(Journals(exit, BotJournalEventType.ImpulseRideEnded).Single().Trace.Message,
            Is.EqualTo("Impuls-Ritt beendet (Rücklauf vom besten Kurs) bei 81080."));

        var closed = h.Fill("1-C0r0", 0.003m, 81080m, 6.3, maker: false);
        var summary = closed.OfType<CycleClosed>().Single().Summary;
        Assert.That(summary.Reason, Is.EqualTo(CloseReason.ImpulseTrailing));
        Assert.That(summary.ImpulseExit, Is.EqualTo(ImpulseExit.Pullback));
        // Net 3.24 − 0.048 − 0.133782 = 3.058218; the regular TP: 2.4 − 0.048 − 0.04848 = 2.30352.
        Assert.That(summary.NetPnl, Is.EqualTo(3.058218m));
        Assert.That(summary.ImpulseExtraPnl, Is.EqualTo(0.754698m));
        Assert.That(Actions(closed), Does.Contain(new ClearPositionStop(PositionStopKind.StopLoss)), "the floor stop goes with the position");
        Assert.That(Actions(closed).OfType<PlaceOrder>().Single().Ref.ToString(), Is.EqualTo("2-B0r0"), "the next cycle starts as after a TP");
    }

    // ================================================================ §9.7 E 3: impulse over before the TP

    [Test]
    public void AnImpulseEndingBeforeTheTakeProfit_PutsItBackOnTheBook_NeverTwoTakeProfits()
    {
        var h = InPosition(WithImpulse());
        RunUpToTheZone(h);
        h.Cancelled("1-T0r0", 5);

        Assert.That(Actions(h.Candle(6, 80450m)), Is.Empty, "+0.94 % - over the 0.3 % fade threshold, still watching");
        var back = h.Candle(7, 80100m); // +0.25 % against minute 4 - under the fade threshold
        Assert.That(Actions(back), Is.EqualTo(new BotCommand[] { TakeProfit("1-T0r1") }));
        Assert.That(Journals(back, BotJournalEventType.ImpulseWatching).Single().Trace.Message,
            Is.EqualTo("Impuls vorbei vor dem Take Profit – Take Profit wieder im Buch."));
        Assert.That(h.Cycle.Orders.Count(o => o.Ref.Role == OrderRole.TakeProfit && o.IsActive), Is.EqualTo(1));
        Assert.That(h.Cycle.TakeProfitPhase, Is.EqualTo(TakeProfitPhase.Resting));
    }

    // ================================================================ §9.7 E 4: fade during the ride

    [Test]
    public void AnImpulseFadingDuringTheRide_ClosesAtTheCandleClose()
    {
        var h = InPosition(WithImpulse());
        RunUpToTheZone(h);
        h.Price(80900m, 5.3);

        h.Candle(6, 80950m);
        h.Candle(7, 80980m);
        var slowing = h.Candle(8, 80990m); // against minute 5 (80 500): +0.61 %
        Assert.That(Actions(slowing), Is.Empty, "still above the fade threshold");
        var flat = h.Candle(9, 80990m); // against minute 6 (80 950): +0.05 %
        Assert.That(Actions(flat), Is.EqualTo(new BotCommand[] { new ClosePosition(OrderRef.Parse("1-C0r0"), OrderSide.Sell, 0.003m, CloseReason.ImpulseTrailing) }));
        Assert.That(Journals(flat, BotJournalEventType.ImpulseRideEnded).Single().Trace.Message, Is.EqualTo("Impuls-Ritt beendet (Impuls abgeflacht) bei 80990."));
        Assert.That(h.Cycle.RideExit, Is.EqualTo(ImpulseExit.Fade));
    }

    [Test]
    public void TheMaximumRideDuration_EndsTheRide()
    {
        var h = InPosition(WithImpulse(maxRide: 2));
        RunUpToTheZone(h);
        h.Price(80900m, 5.3);

        Assert.That(Actions(h.Price(81200m, 6.5)), Is.Empty);
        var expired = h.Price(81300m, 7.4);
        Assert.That(Actions(expired).OfType<ClosePosition>().Single().Reason, Is.EqualTo(CloseReason.ImpulseTrailing));
        Assert.That(h.Cycle.RideExit, Is.EqualTo(ImpulseExit.MaxDuration));
    }

    // ================================================================ §9.7 E 5: through the floor

    [Test]
    public void TheFloorStop_IsAProfitExit_TheBotGoesOn()
    {
        var h = InPosition(WithImpulse()); // TV-1: "Nach Stop Loss: Bot stoppen"
        RunUpToTheZone(h);
        h.Price(80900m, 5.3);

        var fee = 0.003m * 80557.6m * TestData.BtcRules().TakerFeeRate;
        var floor = h.Send(new PositionChangedExternally(At(5.6), 0m, null, ExternalChangeReason.StopLoss, 80557.6m, fee));

        Assert.That(Journals(floor, BotJournalEventType.ImpulseRideEnded).Single().Trace.Message, Is.EqualTo("Impuls-Ritt beendet (Boden-Stop) bei 80557.6."));
        var summary = floor.OfType<CycleClosed>().Single().Summary;
        Assert.That(summary.Reason, Is.EqualTo(CloseReason.ImpulseTrailing));
        Assert.That(summary.ImpulseExit, Is.EqualTo(ImpulseExit.Floor));
        Assert.That(summary.NetPnl, Is.GreaterThan(0), "the floor kept a profit");
        Assert.That(Actions(floor), Does.Not.Contain(new ClearPositionStop(PositionStopKind.StopLoss)), "the floor stop was used up");
        Assert.That(floor.OfType<StatusChanged>(), Is.Empty, "no stop of the bot - it is not a stop loss");
        Assert.That(Actions(floor).OfType<PlaceOrder>().Single().Ref.ToString(), Is.EqualTo("2-B0r0"));
    }

    // ================================================================ Short

    [Test]
    public void Short_RidesTheFallMirrored()
    {
        var config = WithImpulse(TestData.Tv1() with { Direction = TradeDirection.Short });
        var h = Harness(config);
        h.Start(80000m);
        h.FillAtLimit("1-B0r0", 1);
        Assert.That(h.Cycle.TakeProfitPrice, Is.EqualTo(79200m));

        h.Candle(2, 80400m);
        h.Candle(3, 80300m);
        h.Candle(4, 80100m);
        Assert.That(Actions(h.Candle(5, 79500m)), Is.EqualTo(new BotCommand[] { Cancel("1-T0r0") }), "−1.12 % in 3 minutes");

        var ride = h.Price(79190m, 5.3);
        Assert.That(Actions(ride).OfType<SetPositionStop>().Single(), Is.EqualTo(new SetPositionStop(PositionStopKind.StopLoss, 79437.6m)), "the floor above the TP");

        h.Price(78500m, 5.6);
        var exit = h.Price(78900m, 6.3); // 78 500 + 0.5 % = 78 892.5
        Assert.That(Actions(exit), Is.EqualTo(new BotCommand[] { new ClosePosition(OrderRef.Parse("1-C0r0"), OrderSide.Buy, h.Cycle.PositionQuantity, CloseReason.ImpulseTrailing) }));
    }

    // ================================================================ validator, catalog

    [Test]
    public void Validator_RejectsTrailingTakeProfit_AFadeOverTheRise_AndAFloorBeyondTheTakeProfit()
    {
        var trailing = WithImpulse() with
        {
            TakeProfit = TestData.Tv1().TakeProfit with { Mode = TakeProfitMode.Trailing, TrailingActivationPct = 1.2m, TrailingDeviationPct = 0.3m }
        };
        var issue = Errors(trailing).Single(i => i.Message.StartsWith("Impuls-Trailing am TP braucht", StringComparison.Ordinal));
        Assert.That(issue.Fixes.Single().Apply(trailing).TakeProfit.Mode, Is.EqualTo(TakeProfitMode.Regular));

        var fade = WithImpulse() with { Dynamics = WithImpulse().Dynamics! with { ImpulseTrailing = WithImpulse().Dynamics!.ImpulseTrailing! with { FadePct = 1m } } };
        Assert.That(Errors(fade).Select(i => i.Message), Has.Some.Contains("„Impuls vorbei unter“ (1 %) muss kleiner sein als „Impuls ab“ (1 %)"));

        var floor = WithImpulse() with { Dynamics = WithImpulse().Dynamics! with { ImpulseTrailing = WithImpulse().Dynamics!.ImpulseTrailing! with { FloorBufferPct = 1m } } };
        Assert.That(Errors(floor).Select(i => i.Message), Has.Some.Contains("Der Puffer des Bodens (1 %) muss kleiner sein als der Take Profit (1 %)"));

        var switchedOff = DcaDynamics.ToStatic(fade);
        Assert.That(Errors(switchedOff), Is.Empty, "a switched-off block is not checked");
        Assert.That(Errors(WithImpulse()), Is.Empty);

        static IReadOnlyList<ValidationIssue> Errors(DcaBotConfig config)
            => DcaConfigValidator.Evaluate(config, 80000m, TestData.BtcRules()).Issues.Where(i => i.Severity == ValidationSeverity.Error).ToList();
    }

    [Test]
    public void TheCatalog_DescribesEveryField_WithTheDefaultsOfTheBlock()
    {
        var leaves = DcaConfigSchema.FlattenToLeaves(TestData.Tv1() with
        {
            Dynamics = new DynamicsSettings
            {
                ImpulseTrailing = new ImpulseTrailingSettings(), Reentry = new ReentrySettings(), LevelTakeProfit = new LevelTakeProfitSettings(),
                LevelStopLoss = new LevelStopLossSettings(), LevelRetest = new LevelRetestSettings()
            }
        });
        foreach (var descriptor in DcaParameterCatalog.Dynamics)
        {
            Assert.That(leaves, Does.ContainKey(descriptor.Path), descriptor.Path);
            Assert.That(DcaConfigSchema.GetFieldClass(descriptor.Path), Is.EqualTo(descriptor.FieldClass), descriptor.Path);
            if (descriptor.IsOptional)
            {
                Assert.That(leaves[descriptor.Path], Is.EqualTo("null"), descriptor.Path);
            }
            else if (descriptor.DefaultValue is decimal value)
            {
                Assert.That(decimal.Parse(leaves[descriptor.Path], System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(value), descriptor.Path);
            }
        }

        var conditions = new[] { "dynamics.impulseTrailing.condition", "dynamics.reentry.reversalCondition" };
        var fields = leaves.Keys.Where(k => k.StartsWith("dynamics.", StringComparison.Ordinal) && !conditions.Contains(k)
                                            && !k.StartsWith("dynamics.levelTakeProfit.families", StringComparison.Ordinal)
                                            && !k.StartsWith("dynamics.levelStopLoss.families", StringComparison.Ordinal)
                                            && !k.StartsWith("dynamics.levelRetest.families", StringComparison.Ordinal));
        Assert.That(fields, Is.EquivalentTo(DcaParameterCatalog.Dynamics.Select(d => d.Path)), "every field of the blocks has a descriptor");
    }

    // ================================================================ backtest end to end

    [Test]
    public void Backtest_ARunUpThroughTheTakeProfit_RidesAndEarnsMoreThanTheStaticBot()
    {
        // Flat at 100, then +0.3 % a minute to ~103.6, then down 0.4 % a minute.
        var candles = new List<Candle>();
        var price = 100m;
        for (var i = 0; i < 40; i++)
        {
            var next = i < 10 ? 100m : i < 22 ? price * 1.003m : price * 0.996m;
            next = Math.Round(next, 1);
            candles.Add(new Candle(T0.AddMinutes(i), price, Math.Max(price, next), Math.Min(price, next), next, 10m));
            price = next;
        }

        var series = CandleSeries.Create(candles, TimeSpan.FromMinutes(1));
        var settings = new BacktestSettings { FundingMode = FundingMode.Off, SlippageBps = 0m };
        var plain = TestData.Tv1() with { BaseOrder = TestData.Tv1().BaseOrder with { OrderType = DcaOrderType.Market }, StopLoss = TestData.Tv1().StopLoss with { Enabled = false } };
        var dynamic = plain with
        {
            Dynamics = new DynamicsSettings
            {
                ImpulseTrailing = new ImpulseTrailingSettings { WindowMinutes = 2, RisePct = 0.5m, FadePct = 0.2m, ApproachPct = 60m, DeviationPct = 1m }
            }
        };

        var a = BacktestRunner.Run(plain, series, null, TestData.BtcRules(), settings);
        var b = BacktestRunner.Run(dynamic, series, null, TestData.BtcRules(), settings);

        Assert.That(a.Metrics.ImpulseRides, Is.Null, "metrics without impulse trailing look as before");
        Assert.That(BacktestResultSerializer.SerializeMetrics(a.Metrics), Does.Not.Contain("impulse"));
        Assert.That(b.Metrics.ImpulseRides, Is.EqualTo(1));
        Assert.That(b.Metrics.ImpulseExits, Is.EqualTo(new ImpulseExitCounts(0, 1, 0, 0)), "at the top the move over 2 minutes turns negative - faded");
        Assert.That(b.Metrics.ImpulseExtraPnl, Is.GreaterThan(0));
        Assert.That(b.Cycles[0].Reason, Is.EqualTo(CloseReason.ImpulseTrailing));
        Assert.That(b.Cycles[0].NetPnl, Is.GreaterThan(a.Cycles[0].NetPnl), "the ride took more than the regular 1 %");
    }
}
