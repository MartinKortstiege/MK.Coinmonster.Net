using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Gates;
using CryptoManager.Net.Bots.Market;
using CryptoManager.Net.Bots.Optimization;
using NUnit.Framework.Interfaces;
using static CryptoManager.Net.Bots.Tests.EngineHarness;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>
/// Reentry after a pullback (DCA-18, ARCHITEKTUR §9.7 C, tests §9.7 E 6): after a profit the next start waits for the
/// pullback and the reversal; time limit, missed moves, no effect after a stop loss. Every harness is also checked for
/// S16/S17 - snapshots in the waiting state included.
/// </summary>
public class ReentryTests
{
    private static readonly FeatureDefinition Rsi = FeatureDefinition.Parse("rsi(14)@1h");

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

    /// <summary>TV-1 (anchor 80 000, TP 1 % = 80 800) waiting for a pullback of 1 % and a reversal of 0.5 %.</summary>
    private static DcaBotConfig WithReentry(DcaBotConfig? config = null, int? maxWait = null, ReentryTimeout onTimeout = ReentryTimeout.Wait,
        EntryGateDefinition? condition = null)
        => (config ?? TestData.Tv1()) with
        {
            Dynamics = new DynamicsSettings
            {
                Reentry = new ReentrySettings { PullbackPct = 1m, ReversalPct = 0.5m, MaxWaitMinutes = maxWait, OnTimeout = onTimeout, ReversalCondition = condition }
            }
        };

    /// <summary>Base filled at 80 000 (minute 1), the TP at minute 2.</summary>
    private IReadOnlyList<BotCommand> AfterTakeProfit(EngineHarness h)
    {
        h.Start(80000m);
        h.FillAtLimit("1-B0r0", 1);
        h.Price(h.Cycle.TakeProfitPrice!.Value, 2);
        return h.FillAtLimit("1-T0r0", 2);
    }

    private static string? BaseOrder(IEnumerable<BotCommand> commands) => commands.OfType<PlaceOrder>().SingleOrDefault(p => p.Ref.Role == OrderRole.Base)?.Ref.ToString();

    // ================================================================ §9.7 E 6: pullback and reversal

    [Test]
    public void AfterATakeProfit_TheNextCycleWaitsForPullbackAndReversal()
    {
        var h = Harness(WithReentry());

        var closed = AfterTakeProfit(h);
        Assert.That(closed.OfType<CycleClosed>().Single().Summary.Reason, Is.EqualTo(CloseReason.TakeProfit));
        Assert.That(BaseOrder(closed), Is.Null, "no new cycle right after the TP");
        Assert.That(Journals(closed, BotJournalEventType.ReentryWaiting).Single().Trace.Message,
            Is.EqualTo("Verkauf bei 80800 – wartet auf Rücksetzer 1 % (79992)."));
        Assert.That(DcaBotStateSerializer.Serialize(h.State), Does.Contain("\"reentry\":{\"exitPrice\":80800"), "the waiting state is part of the snapshot");

        Assert.That(Actions(h.Price(80000m, 3)), Is.Empty, "−0.99 % - not yet the pullback");
        var armed = h.Price(79990m, 4);
        Assert.That(Actions(armed), Is.Empty);
        Assert.That(Journals(armed, BotJournalEventType.ReentryArmed).Single().Trace.Message,
            Is.EqualTo("Rücksetzer 1 % erreicht bei 79990 – bereit, wartet auf Drehung 0.5 %."));

        Assert.That(Actions(h.Price(79600m, 5)), Is.Empty, "a new low");
        Assert.That(Actions(h.Price(79990m, 6)), Is.Empty, "+0.49 % from the low");
        var reversal = h.Price(80000m, 7);
        Assert.That(Journals(reversal, BotJournalEventType.ReentryReleased).Single().Trace.Message,
            Is.EqualTo("Drehung 0.5 % vom Tief 79600 bei 80000 – neuer Zyklus."));
        Assert.That(Actions(reversal).OfType<PlaceOrder>().Single(), Is.EqualTo(Limit("2-B0r0", OrderSide.Buy, 80000m, 0.003m)));

        Assert.That(h.State.Reentry, Is.Null);
        Assert.That(h.State.ReentryTotals, Is.EqualTo(new ReentryTotals { Reentries = 1, TotalWait = TimeSpan.FromMinutes(5) }));
    }

    [Test]
    public void Short_WaitsForTheRiseAndTheTurnDown()
    {
        var h = Harness(WithReentry(TestData.Tv1() with { Direction = TradeDirection.Short }));
        var closed = AfterTakeProfit(h);
        Assert.That(Journals(closed, BotJournalEventType.ReentryWaiting).Single().Trace.Message,
            Is.EqualTo("Verkauf bei 79200 – wartet auf Rücksetzer 1 % (79992)."));

        Assert.That(Journals(h.Price(80000m, 4), BotJournalEventType.ReentryArmed), Has.Count.EqualTo(1), "+1.01 % above the exit");
        h.Price(80400m, 5);
        Assert.That(Actions(h.Price(80000m, 6)), Is.Empty, "−0.4975 % from the high");
        var reversal = h.Price(79990m, 7);
        Assert.That(Journals(reversal, BotJournalEventType.ReentryReleased).Single().Trace.Message,
            Is.EqualTo("Drehung 0.5 % vom Hoch 80400 bei 79990 – neuer Zyklus."));
        Assert.That(Actions(reversal).OfType<PlaceOrder>().Single().Side, Is.EqualTo(OrderSide.Sell));
    }

    [Test]
    public void WithoutAPullback_TheBotStaysOut_TheTimeLimitOnlyNotes_AndTheMissedMoveCounts()
    {
        var h = Harness(WithReentry(maxWait: 30));
        AfterTakeProfit(h);

        Assert.That(Actions(h.Price(81000m, 10)), Is.Empty);
        var ranAway = h.Price(81700m, 20);
        Assert.That(Actions(ranAway), Is.Empty);
        Assert.That(Journals(ranAway, BotJournalEventType.ReentryWaiting).Single().Trace.Message,
            Is.EqualTo("Kurs ohne Rücksetzer 1 % über dem Verkaufspreis (81700) – Bewegung verpasst, der Bot wartet weiter."));
        Assert.That(Journals(h.Price(81800m, 25), BotJournalEventType.ReentryWaiting), Is.Empty, "counted once per wait");

        var limit = h.Price(81500m, 32.5);
        Assert.That(Actions(limit), Is.Empty, "\"weiter warten\" is the default (decided 2026-10-28)");
        Assert.That(Journals(limit, BotJournalEventType.ReentryWaiting).Single().Trace.Message,
            Is.EqualTo("Zeitlimit 30 min erreicht – der Bot wartet weiter auf Rücksetzer und Drehung."));
        Assert.That(h.Last.OfType<Journal>().Count(), Is.EqualTo(1));
        Assert.That(h.Price(81400m, 40).OfType<Journal>(), Is.Empty, "noted once");

        Assert.That(h.State.Reentry, Is.Not.Null);
        Assert.That(h.State.ReentryTotals, Is.EqualTo(new ReentryTotals { MissedMoves = 1 }));
    }

    [Test]
    public void TheTimeLimit_WithANormalStart_StartsTheNextCycle()
    {
        var h = Harness(WithReentry(maxWait: 30, onTimeout: ReentryTimeout.Start));
        AfterTakeProfit(h);

        Assert.That(Actions(h.Price(81000m, 31.9)), Is.Empty);
        var start = h.Price(81000m, 32);
        Assert.That(Journals(start, BotJournalEventType.ReentryReleased).Single().Trace.Message,
            Is.EqualTo("Zeitlimit 30 min ohne Wiedereinstieg abgelaufen – der nächste Zyklus startet normal."));
        Assert.That(BaseOrder(start), Is.EqualTo("2-B0r0"));
        Assert.That(h.State.ReentryTotals, Is.EqualTo(new ReentryTotals { TimeLimitStarts = 1, TotalWait = TimeSpan.FromMinutes(30) }));
    }

    [Test]
    public void TheReversalCondition_IsCheckedAtTheCandleClose()
    {
        var rsiAbove40 = new IndicatorThresholdSpec(Rsi, ComparisonOperator.GreaterThan, 40m);
        var h = Harness(WithReentry(condition: rsiAbove40.ToDefinition()));
        AfterTakeProfit(h);
        Assert.That(Journals(h.Price(79900m, 3), BotJournalEventType.ReentryArmed).Single().Trace.Message,
            Is.EqualTo($"Rücksetzer 1 % erreicht bei 79900 – bereit, wartet auf Drehung ({rsiAbove40.Text})."));

        Assert.That(Actions(h.Price(80500m, 3.5)), Is.Empty, "a price alone never confirms the condition");
        Assert.That(Actions(Close(h, 4, 79800m, rsi: 38)), Is.Empty);
        var confirmed = Close(h, 5, 79700m, rsi: 42);
        Assert.That(Journals(confirmed, BotJournalEventType.ReentryReleased).Single().Trace.Message,
            Is.EqualTo($"Drehung bestätigt ({rsiAbove40.Text}) bei 79700 – neuer Zyklus."));
        Assert.That(BaseOrder(confirmed), Is.EqualTo("2-B0r0"));
    }

    // ================================================================ no effect after a stop loss or a stop

    [Test]
    public void AfterAStopLoss_TheBotStartsAsWithoutTheBlock()
    {
        var restart = TestData.Tv1() with { StopLoss = TestData.Tv1().StopLoss with { AfterHit = AfterStopLossAction.NewCycle } };
        var plain = Harness(restart);
        var dynamic = Harness(WithReentry(restart));
        foreach (var h in new[] { plain, dynamic })
        {
            h.Start(80000m);
            h.FillAtLimit("1-B0r0", 1);
            var stopLoss = h.Cycle.StopLossPrice!.Value;
            h.Send(new PositionChangedExternally(At(2), 0m, null, ExternalChangeReason.StopLoss, stopLoss, 0.1m));
        }

        Assert.That(dynamic.State.Reentry, Is.Null);
        Assert.That(BaseOrder(dynamic.Last), Is.EqualTo("2-B0r0"));
        Assert.That(DcaBotStateSerializer.Serialize(Actions(dynamic.All)), Is.EqualTo(DcaBotStateSerializer.Serialize(Actions(plain.All))));
    }

    [Test]
    public void AStoppedBot_DoesNotWait()
    {
        var h = Harness(WithReentry());
        h.Start(80000m);
        h.FillAtLimit("1-B0r0", 1);
        h.Send(new StopRequested(At(2), StopMode.ClosePosition));
        h.Fill("1-C0r0", 0.003m, 80500m, 2, maker: false);

        Assert.That(h.State.Status, Is.EqualTo(BotStatus.Stopped));
        Assert.That(h.State.Reentry, Is.Null);
    }

    [Test]
    public void SwitchedOffWhileWaiting_TheNextCycleStartsAtOnce()
    {
        var config = WithReentry();
        var h = Harness(config);
        AfterTakeProfit(h);

        var off = h.Send(new ConfigChangeRequested(At(3), DcaDynamics.ToStatic(config)));
        Assert.That(Journals(off, BotJournalEventType.ReentryReleased).Single().Trace.Message,
            Is.EqualTo("Wiedereinstieg ausgeschaltet – der nächste Zyklus startet normal."));
        Assert.That(BaseOrder(off), Is.EqualTo("2-B0r0"));
    }

    [Test]
    public void WithoutTheBlock_EventsAndStatesStayAsBefore()
    {
        var plain = Harness(TestData.Tv1());
        var switchedOff = Harness(DcaDynamics.ToStatic(WithReentry()));
        foreach (var h in new[] { plain, switchedOff })
        {
            AfterTakeProfit(h);
            h.Price(79000m, 3);
        }

        Assert.That(DcaBotStateSerializer.Serialize(switchedOff.All), Is.EqualTo(DcaBotStateSerializer.Serialize(plain.All)));
        Assert.That(DcaBotStateSerializer.Serialize(switchedOff.State), Does.Not.Contain("reentry"));
    }

    // ================================================================ validator, optimizer features

    [Test]
    public void Validator_RejectsAReversalNotBelowThePullback_AndAConditionWithoutIndicators()
    {
        var reversal = WithReentry() with { Dynamics = WithReentry().Dynamics! with { Reentry = WithReentry().Dynamics!.Reentry! with { ReversalPct = 1m } } };
        Assert.That(Errors(reversal, indicators: true).Select(i => i.Message),
            Has.Some.Contains("Die Drehung (1 %) muss kleiner sein als der Rücksetzer (1 %)"));
        Assert.That(Errors(DcaDynamics.ToStatic(reversal), indicators: true), Is.Empty, "a switched-off block is not checked");

        var condition = WithReentry(condition: new IndicatorThresholdSpec(Rsi, ComparisonOperator.GreaterThan, 40m).ToDefinition());
        Assert.That(Errors(condition, indicators: false).Select(i => i.Message), Has.Some.StartsWith("Wiedereinstieg mit Indikator-Bedingung"));
        Assert.That(Errors(condition, indicators: true), Is.Empty, "the condition replaces the percentage");
        Assert.That(Errors(WithReentry(), indicators: false), Is.Empty);

        static IReadOnlyList<ValidationIssue> Errors(DcaBotConfig config, bool indicators)
            => DcaConfigValidator.Evaluate(config, 80000m, TestData.BtcRules(), DcaValidationContext.Default with { IndicatorsAvailable = indicators })
                .Issues.Where(i => i.Severity == ValidationSeverity.Error).ToList();
    }

    [Test]
    public void TheConditionsOfDynamicsBlocks_AreFeaturesTheHostAndTheOptimizerCompute()
    {
        var rsi15 = FeatureDefinition.Parse("rsi(14)@15m");
        var config = WithReentry(condition: new IndicatorThresholdSpec(Rsi, ComparisonOperator.GreaterThan, 40m).ToDefinition()) with
        {
            Dynamics = WithReentry().Dynamics! with
            {
                ImpulseTrailing = new ImpulseTrailingSettings { Condition = new IndicatorThresholdSpec(rsi15, ComparisonOperator.GreaterThan, 70m).ToDefinition() },
                Reentry = WithReentry().Dynamics!.Reentry! with { ReversalCondition = new IndicatorThresholdSpec(Rsi, ComparisonOperator.GreaterThan, 40m).ToDefinition() }
            }
        };

        var expected = new[] { Rsi.Name, rsi15.Name }.Order(StringComparer.Ordinal);
        Assert.That(IndicatorGates.RequiredFeatures(config).Select(f => f.Name), Is.EqualTo(expected));
        Assert.That(ParameterSpace.FeatureUniverse(config).Select(f => f.Name), Is.EqualTo(expected), "otherwise the job lacks them (seen in Y3 for the impulse condition)");
        Assert.That(ParameterSpace.FeatureUniverse(DcaDynamics.ToStatic(config)), Is.Empty);
    }

    // ================================================================ backtest end to end

    [Test]
    public void Backtest_TheBotReentersLowerAfterThePullback()
    {
        // Flat at 100, up through the TP (101) to 101.5, down to 99.4 (−1.6 % from the exit), up again.
        decimal[] closes = [100m, 100m, 100m, 100m, 100m, 100m, 100m, 100m, 100m, 100m, 100.4m, 100.8m, 101.2m, 101.5m, 101m, 100.5m, 100m, 99.6m,
            99.4m, 99.8m, 100m, 100.2m, 100.4m, 100.6m, 100.8m];
        var candles = new List<Candle>();
        var open = 100m;
        for (var i = 0; i < closes.Length; i++)
        {
            candles.Add(new Candle(T0.AddMinutes(i), open, Math.Max(open, closes[i]), Math.Min(open, closes[i]), closes[i], 10m));
            open = closes[i];
        }

        var series = CandleSeries.Create(candles, TimeSpan.FromMinutes(1));
        var settings = new BacktestSettings { FundingMode = FundingMode.Off, SlippageBps = 0m };
        var plain = TestData.Tv1() with { BaseOrder = TestData.Tv1().BaseOrder with { OrderType = DcaOrderType.Market }, StopLoss = TestData.Tv1().StopLoss with { Enabled = false } };

        var a = BacktestRunner.Run(plain, series, null, TestData.BtcRules(), settings);
        var b = BacktestRunner.Run(WithReentry(plain), series, null, TestData.BtcRules(), settings);

        Assert.That(a.Metrics.Reentries, Is.Null, "metrics without the block look as before");
        Assert.That(BacktestResultSerializer.SerializeMetrics(a.Metrics), Does.Not.Contain("reentr"));
        Assert.That(b.Metrics.Reentries, Is.EqualTo(1));
        Assert.That(b.Metrics.ReentryTimeLimitStarts, Is.EqualTo(0));
        Assert.That(b.Metrics.ReentryMissedMoves, Is.EqualTo(0));
        Assert.That(b.Metrics.AverageReentryWait, Is.GreaterThan(TimeSpan.FromMinutes(5)).And.LessThan(TimeSpan.FromMinutes(10)));
        Assert.That(b.Metrics.ReentryWaitingSince, Is.Null, "the second cycle runs at the end");

        var secondBase = (BacktestResult r) => r.Fills.Where(f => f.OrderRef?.Role == OrderRole.Base).Skip(1).First().Price;
        Assert.That(secondBase(a), Is.GreaterThanOrEqualTo(101m), "the static bot buys again right after the TP");
        Assert.That(secondBase(b), Is.LessThanOrEqualTo(100m), "the dynamic bot only after the pullback and the turn");
    }

    /// <summary>A closed 1m candle with the RSI known at its close.</summary>
    private static IReadOnlyList<BotCommand> Close(EngineHarness h, double minute, decimal close, double rsi)
    {
        var time = At(minute);
        return h.Send(new CandleClosed(time, new Candle(time.AddMinutes(-1), close, close, close, close, 1m),
            new MarketContext(time, MarketPhase.Unknown, new Dictionary<string, double> { [Rsi.Name] = rsi })));
    }
}
