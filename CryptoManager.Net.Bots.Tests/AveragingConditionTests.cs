using System.Text.Json;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Gates;
using CryptoManager.Net.Bots.Market;
using NUnit.Framework.Interfaces;
using static CryptoManager.Net.Bots.Tests.EngineHarness;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>
/// The averaging condition (I3, ARCHITEKTUR §6.4 S18-S21, §9.6): averaging orders only while an indicator condition
/// holds - withdrawn and placed again, or bought at market once a level is reached. Every harness is additionally
/// checked for S16/S17 like in <see cref="DcaEngineTests"/>.
/// </summary>
public class AveragingConditionTests
{
    private static readonly FeatureDefinition Rsi = FeatureDefinition.Parse("rsi(14)@1h");
    private static readonly IndicatorThresholdSpec RsiBelow35 = new(Rsi, ComparisonOperator.LessThan, 35m);
    private static readonly BacktestSettings Settings = new() { FundingMode = FundingMode.Off };

    private readonly List<EngineHarness> _harnesses = [];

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

    private EngineHarness Harness(DcaBotConfig config)
    {
        var harness = new EngineHarness(config);
        _harnesses.Add(harness);
        return harness;
    }

    private static DcaBotConfig WithCondition(AveragingConditionMode mode, DcaBotConfig? config = null)
    {
        var c = config ?? TestData.Tv1();
        return c with { Averaging = c.Averaging with { Condition = new AveragingCondition { Mode = mode, Gate = RsiBelow35.ToDefinition() } } };
    }

    /// <summary>A closed 1m candle with the RSI known at its close (null = not available).</summary>
    private static IReadOnlyList<BotCommand> Close(EngineHarness h, double minute, decimal close, double? rsi, decimal? low = null)
    {
        var time = At(minute);
        var features = rsi is { } value ? new Dictionary<string, double> { [Rsi.Name] = value } : new Dictionary<string, double>();
        return h.Send(new CandleClosed(time, new Candle(time.AddMinutes(-1), close, close, low ?? close, close, 1m),
            new MarketContext(time, MarketPhase.Unknown, features)));
    }

    private static PlaceOrder Market(string orderRef, OrderSide side, decimal quantity)
        => new(OrderRef.Parse(orderRef), side, OrderKind.Market, null, quantity, false);

    private static string WorkingTakeProfit(EngineHarness h)
        => h.Cycle.Orders.Single(o => o.Ref.Role == OrderRole.TakeProfit && o.IsWorking).Ref.ToString();

    // ================================================================ S18 place while true

    [Test]
    public void S18_PlaceWhileTrue_WithdrawsAndPlacesAgain_CountsHeldBackAndMissedLevels()
    {
        var h = Harness(WithCondition(AveragingConditionMode.PlaceWhileTrue));
        h.Start(80000m);

        // Base filled before any candle closed: no RSI yet - the MOs are held back; SL (worst case: all MOs filled) and TP as always.
        var filled = h.FillAtLimit("1-B0r0", 1);
        Assert.That(Actions(filled), Is.EqualTo(new BotCommand[]
        {
            new SetPositionStop(PositionStopKind.StopLoss, 73799.8m),
            Limit("1-T0r0", OrderSide.Sell, 80800m, 0.003m, reduceOnly: true)
        }));
        Assert.That(Journals(filled, BotJournalEventType.AveragingOrderHeldBack).Single().Trace.Message,
            Is.EqualTo("MO 1, 2, 3 zurückgehalten (rsi(14)@1h < 35 nicht erfüllt)."));
        Assert.That(h.Cycle.AveragingWithheld, Is.True);

        // RSI below 35 at a close: the ladder is placed as without the condition.
        var released = Close(h, 2, 79500m, 30);
        Assert.That(Actions(released), Is.EqualTo(new BotCommand[]
        {
            Limit("1-M1r0", OrderSide.Buy, 78800m, 0.002m),
            Limit("1-M2r0", OrderSide.Buy, 77360m, 0.003m),
            Limit("1-M3r0", OrderSide.Buy, 75632m, 0.004m)
        }));
        Assert.That(Journals(released, BotJournalEventType.AveragingOrderReleased).Single().Trace.Message,
            Is.EqualTo("Nachkauf-Bedingung erfüllt (rsi(14)@1h < 35) – MOs werden wieder platziert."));
        Assert.That(Actions(Close(h, 3, 79400m, 32)), Is.Empty, "still true - nothing to do");

        // Not any more: the unfilled MOs are withdrawn - journaled once, not on every candle.
        var withdrawn = Close(h, 4, 79300m, 50);
        Assert.That(Actions(withdrawn), Is.EqualTo(new BotCommand[] { Cancel("1-M1r0"), Cancel("1-M2r0"), Cancel("1-M3r0") }));
        Assert.That(Journals(withdrawn, BotJournalEventType.AveragingOrderHeldBack).Single().Trace.Message,
            Is.EqualTo("MO 1, 2, 3 zurückgehalten (rsi(14)@1h < 35 nicht erfüllt)."));
        h.Cancelled("1-M1r0", 4);
        h.Cancelled("1-M2r0", 4);
        Assert.That(Actions(h.Cancelled("1-M3r0", 4)), Is.Empty, "confirmed cancels place nothing while the condition fails");

        // A wick through MO 1 while it is held back: missed for now.
        var wick = Close(h, 5, 79000m, 55, low: 78700m);
        Assert.That(Actions(wick), Is.Empty);
        Assert.That(Journals(wick, BotJournalEventType.AveragingOrderHeldBack), Is.Empty);
        Assert.That(h.Cycle.Ladder.Select(l => l.ReachedWhileHeldBack), Is.EqualTo(new[] { true, false, false }));

        // True again: placed again with the next revision.
        Assert.That(Actions(Close(h, 6, 79100m, 30)), Is.EqualTo(new BotCommand[]
        {
            Limit("1-M1r1", OrderSide.Buy, 78800m, 0.002m),
            Limit("1-M2r1", OrderSide.Buy, 77360m, 0.003m),
            Limit("1-M3r1", OrderSide.Buy, 75632m, 0.004m)
        }));

        h.Price(80800m, 7);
        var summary = h.FillAtLimit("1-T0r0", 7).OfType<CycleClosed>().Single().Summary;
        Assert.That(summary.AveragingOrdersFilled, Is.Zero);
        Assert.That(summary.AveragingHeldBack, Is.EqualTo(3));
        Assert.That(summary.AveragingMissed, Is.EqualTo(1), "MO 1 reached while held back, never filled");
        Assert.That(h.Cycle.Number, Is.EqualTo(2), "the next cycle starts as without condition");
    }

    [Test]
    public void S19_PlaceWhileTrue_NeverTwoOrdersForOneLevel_AndAPartFilledWhileWithdrawnIsSkipped()
    {
        var h = Harness(WithCondition(AveragingConditionMode.PlaceWhileTrue));
        h.Start(80000m);
        Close(h, 0.5, 80000m, 30);
        Assert.That(Actions(h.FillAtLimit("1-B0r0", 1)).OfType<PlaceOrder>().Count(p => p.Ref.Role == OrderRole.Averaging), Is.EqualTo(3),
            "RSI known and below 35 at the fill: placed right away");
        Assert.That(Actions(Close(h, 2, 79500m, 50)), Is.EqualTo(new BotCommand[] { Cancel("1-M1r0"), Cancel("1-M2r0"), Cancel("1-M3r0") }));

        // Live: MO 1 filled partly before its cancel took effect; MO 1 and 2 are not confirmed gone yet when the condition holds again.
        h.Fill("1-M1r0", 0.001m, 78800m, 2.5);
        h.Cancelled("1-M3r0", 2.5);
        Assert.That(Actions(Close(h, 3, 79000m, 30)), Is.EqualTo(new BotCommand[] { Limit("1-M3r1", OrderSide.Buy, 75632m, 0.004m) }),
            "MO 1 and 2 are still on their way out");

        // The cancels arrive: MO 2 is placed again; MO 1 is skipped - its filled part is in the position.
        Assert.That(Actions(h.Cancelled("1-M2r0", 3.5)), Is.EqualTo(new BotCommand[] { Limit("1-M2r1", OrderSide.Buy, 77360m, 0.003m) }));
        var skipped = h.Cancelled("1-M1r0", 3.5);
        Assert.That(Actions(skipped), Is.Empty);
        Assert.That(Journals(skipped, BotJournalEventType.AveragingOrderSkipped).Single().Trace.Message,
            Is.EqualTo("MO 1 wird übersprungen (nach dem Zurückziehen teilweise gefüllt)."));
        Assert.That(h.Cycle.Ladder.Select(l => l.Status), Is.EqualTo(new[] { LadderLevelStatus.Skipped, LadderLevelStatus.Placed, LadderLevelStatus.Placed }));
        Assert.That(h.Cycle.PositionQuantity, Is.EqualTo(0.004m));
    }

    // ================================================================ S20 market after level

    [Test]
    public void S20_MarketAfterLevel_BuysReachedLevelsAtTheClose_OnlyWhileTheConditionHolds()
    {
        var h = Harness(WithCondition(AveragingConditionMode.MarketAfterLevel));
        h.Start(80000m);
        var filled = h.FillAtLimit("1-B0r0", 1);
        Assert.That(Actions(filled), Is.EqualTo(new BotCommand[]
        {
            new SetPositionStop(PositionStopKind.StopLoss, 73799.8m),
            Limit("1-T0r0", OrderSide.Sell, 80800m, 0.003m, reduceOnly: true)
        }), "no MO on the book in this mode");
        Assert.That(Journals(filled, BotJournalEventType.AveragingOrderHeldBack), Is.Empty);

        Assert.That(Actions(Close(h, 2, 79000m, 30)), Is.Empty, "condition true, no level reached");
        Assert.That(Actions(Close(h, 3, 79000m, 30, low: 78500m)), Is.Empty, "a wick is not enough - the close decides");

        var held = Close(h, 4, 78500m, 50);
        Assert.That(Actions(held), Is.Empty);
        Assert.That(Journals(held, BotJournalEventType.AveragingOrderHeldBack).Single().Trace.Message,
            Is.EqualTo("MO 1 zurückgehalten (Level erreicht, rsi(14)@1h < 35 nicht erfüllt)."));
        Assert.That(Journals(Close(h, 5, 78600m, 50), BotJournalEventType.AveragingOrderHeldBack), Is.Empty, "journaled once per level");

        // Condition true and the close below MO 1 and MO 2: both bought at market, in ladder order.
        var bought = Close(h, 6, 77000m, 30);
        Assert.That(Actions(bought), Is.EqualTo(new BotCommand[] { Market("1-M1r0", OrderSide.Buy, 0.002m), Market("1-M2r0", OrderSide.Buy, 0.003m) }));
        Assert.That(Journals(bought, BotJournalEventType.AveragingOrderReleased).Single().Trace.Message,
            Is.EqualTo("MO 1, 2 zum Markt nachgekauft (Level erreicht, rsi(14)@1h < 35 erfüllt)."));
        Assert.That(Actions(Close(h, 6.5, 77000m, 30)), Is.Empty, "bought once, even before the fills arrive");

        h.Fill("1-M1r0", 0.002m, 77000m, 7, maker: false);
        h.Fill("1-M2r0", 0.003m, 77000m, 7, maker: false);
        Assert.That(h.Cycle.AveragingOrdersFilled, Is.EqualTo(2));
        Assert.That(h.Cycle.AveragePrice, Is.EqualTo(78125m), "(0.003 × 80 000 + 0.005 × 77 000) / 0.008");
        Assert.That(h.Cycle.Orders.Where(o => o.Ref.Role == OrderRole.Averaging && o.IsActive), Is.Empty, "no limit MO after the fills either");

        var tp = h.Order(WorkingTakeProfit(h));
        h.Price(tp.Price!.Value, 8);
        var summary = h.FillAtLimit(WorkingTakeProfit(h), 8).OfType<CycleClosed>().Single().Summary;
        Assert.That(summary.AveragingHeldBack, Is.EqualTo(1));
        Assert.That(summary.AveragingMissed, Is.Zero, "MO 1 was held back once but bought later");
    }

    [Test]
    public void S20_MarketAfterLevel_ALevelLeftBehind_IsMissed()
    {
        var h = Harness(WithCondition(AveragingConditionMode.MarketAfterLevel));
        h.Start(80000m);
        h.FillAtLimit("1-B0r0", 1);
        Close(h, 2, 78500m, 50);
        Assert.That(Actions(Close(h, 3, 79500m, 30)), Is.Empty, "true again, but the close is back above MO 1");

        h.Price(80800m, 4);
        var summary = h.FillAtLimit("1-T0r0", 4).OfType<CycleClosed>().Single().Summary;
        Assert.That((summary.AveragingHeldBack, summary.AveragingMissed), Is.EqualTo((1, 1)));
    }

    // ================================================================ S21 always true = no condition

    [Test]
    public void S21_AlwaysTrue_EmitsExactlyTheCommandsOfABotWithoutCondition()
    {
        IReadOnlyList<BotCommand> Run(DcaBotConfig config)
        {
            var h = Harness(config);
            h.Start(80000m);
            Close(h, 0.5, 80000m, 30);
            h.FillAtLimit("1-B0r0", 1);
            Close(h, 2, 78800m, 30, low: 78800m);
            h.Price(78800m, 2);
            h.FillAtLimit("1-M1r0", 2);
            Close(h, 3, 77360m, 30);
            h.FillAtLimit("1-M2r0", 3);
            var tp = h.Order(WorkingTakeProfit(h));
            h.Price(tp.Price!.Value, 4);
            h.FillAtLimit(WorkingTakeProfit(h), 4);
            Close(h, 5, tp.Price!.Value, 30);
            return h.All;
        }

        var without = Run(TestData.Tv1());
        var with = Run(WithCondition(AveragingConditionMode.PlaceWhileTrue));
        Assert.That(without.OfType<CycleClosed>().Single().Summary.AveragingOrdersFilled, Is.EqualTo(2));
        Assert.That(DcaBotStateSerializer.Serialize(with.ToList()), Is.EqualTo(DcaBotStateSerializer.Serialize(without.ToList())),
            "same orders, journal and cycle summary");
    }

    [Test]
    public void S21_AlwaysTrue_InTheBacktest_SameFillsCyclesAndMetrics()
    {
        // The entry condition makes every cycle start at a candle close - with the RSI known, as in a running live bot.
        var entry = TestData.Tv1() with { EntryGates = [RsiBelow35.ToDefinition()] };
        var candles = BacktestData.Synthetic(3, basePrice: 80_000m, amplitudePct: 3);
        var always = new RsiProvider(_ => 30);

        var without = BacktestRunner.Run(entry, candles, null, TestData.BtcRules(), Settings, always);
        var with = BacktestRunner.Run(WithCondition(AveragingConditionMode.PlaceWhileTrue, entry), candles, null, TestData.BtcRules(), Settings, always);

        Assert.That(without.Metrics.Cycles, Is.GreaterThan(1));
        Assert.That(without.Fills.Count(f => f.OrderRef?.Role == OrderRole.Averaging), Is.GreaterThan(0), "the run averages at all");
        Assert.That(Json(with.Fills), Is.EqualTo(Json(without.Fills)));
        Assert.That(Json(with.Cycles), Is.EqualTo(Json(without.Cycles)));
        Assert.That((with.Metrics.HeldBackAveragingOrders, with.Metrics.MissedAveragingLevels), Is.EqualTo((0, 0)));
        Assert.That(BacktestResultSerializer.SerializeMetrics(with.Metrics with { HeldBackAveragingOrders = null, MissedAveragingLevels = null }),
            Is.EqualTo(BacktestResultSerializer.SerializeMetrics(without.Metrics)));
    }

    // ================================================================ backtest metrics

    [TestCase(AveragingConditionMode.PlaceWhileTrue)]
    [TestCase(AveragingConditionMode.MarketAfterLevel)]
    public void Backtest_CountsHeldBackAndMissedLevels_TheSameWithMetricsOnly(AveragingConditionMode mode)
    {
        // RSI below 35 only in the first two hours of every four.
        var config = WithCondition(mode);
        var candles = BacktestData.Synthetic(5, basePrice: 80_000m, amplitudePct: 3);
        var provider = new RsiProvider(t => t.Hour % 4 < 2 ? 30 : 50);

        var full = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), Settings, provider);
        var lean = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), Settings, provider, options: new BacktestRunOptions { MetricsOnly = true });
        var free = BacktestRunner.Run(TestData.Tv1(), candles, null, TestData.BtcRules(), Settings, provider);

        Assert.That(full.Metrics.HeldBackAveragingOrders, Is.GreaterThan(0));
        Assert.That(full.Metrics.MissedAveragingLevels, Is.GreaterThan(0).And.LessThanOrEqualTo(full.Metrics.HeldBackAveragingOrders));
        Assert.That(full.Cycles.Sum(c => c.AveragingHeldBack), Is.LessThanOrEqualTo(full.Metrics.HeldBackAveragingOrders), "plus the open cycle");
        Assert.That(BacktestResultSerializer.SerializeMetrics(lean.Metrics), Is.EqualTo(BacktestResultSerializer.SerializeMetrics(full.Metrics)));

        var averagingFills = full.Fills.Where(f => f.OrderRef?.Role == OrderRole.Averaging).ToList();
        Assert.That(averagingFills, Is.Not.Empty);
        if (mode == AveragingConditionMode.MarketAfterLevel)
        {
            Assert.That(averagingFills.All(f => !f.IsMaker), Is.True, "market buys");
        }
        else
        {
            // Resting limits fill as maker; a level passed while held back is bought right away (taker) at the release.
            Assert.That(averagingFills.Any(f => f.IsMaker), Is.True);
            Assert.That(averagingFills.Where(f => !f.IsMaker).Select(f => (f.Time.Hour % 4, f.Time.Minute, f.Time.Second)), Is.All.EqualTo((0, 0, 0)));
        }

        Assert.That(averagingFills.Select(f => f.Time.Hour % 4 < 2 || f.Time.Minute == 0 && f.Time.Hour % 4 == 2), Is.All.True,
            "only filled while RSI < 35 (or at the close where it held)");

        Assert.That(free.Metrics.HeldBackAveragingOrders, Is.Null);
        Assert.That(BacktestResultSerializer.SerializeMetrics(free.Metrics), Does.Not.Contain("heldBack").And.Not.Contain("missed"),
            "metrics without condition look as before");
    }

    // ================================================================ config, validator, editor

    [Test]
    public void Config_WithoutCondition_KeepsItsHash_WithConditionRoundTrips()
    {
        // Schema v2 (DCA-16, 2026-10-28) changed every hash once; within v2 a config without condition hashes like this
        // (the same check guarded I3 against v1's hashes before).
        Assert.That(DcaConfigSchema.ComputeHash(TestData.Tv1()), Is.EqualTo(DynamicsTests.Tv1HashV2));
        Assert.That(DcaConfigSchema.ComputeHash(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT")), Is.EqualTo(DynamicsTests.DefaultHashV2));
        Assert.That(DcaConfigSchema.ToCanonicalJson(TestData.Tv1()), Does.Not.Contain("condition"));

        var config = WithCondition(AveragingConditionMode.MarketAfterLevel);
        var json = DcaConfigSchema.ToCanonicalJson(config);
        Assert.That(json, Does.Contain("\"condition\":{\"mode\":\"MarketAfterLevel\","));
        var back = DcaConfigSchema.Deserialize(json);
        Assert.That(back.Averaging.Condition!.Mode, Is.EqualTo(AveragingConditionMode.MarketAfterLevel));
        Assert.That(IndicatorGates.TryParse(back.Averaging.Condition.Gate, out _), Is.EqualTo(RsiBelow35));
        Assert.That(DcaConfigSchema.ComputeHash(back), Is.EqualTo(DcaConfigSchema.ComputeHash(config)));
        Assert.That(DcaConfigSchema.ComputeHash(config), Is.Not.EqualTo(DcaConfigSchema.ComputeHash(TestData.Tv1())));

        var changes = DcaConfigSchema.ClassifyChanges(TestData.Tv1(), config);
        Assert.That(changes, Is.Not.Empty);
        Assert.That(changes.All(c => c.FieldClass == FieldClass.Ladder), Is.True, "a running cycle keeps its condition (E6)");
        Assert.That(IndicatorGates.RequiredFeatures(config).Select(f => f.Name), Is.EqualTo(new[] { Rsi.Name }), "the host computes the feature");
    }

    [Test]
    public void V01_ChecksTheAveragingCondition()
    {
        var config = WithCondition(AveragingConditionMode.PlaceWhileTrue);
        var app = DcaValidationContext.Default with { IndicatorsAvailable = true };

        IReadOnlyList<ValidationIssue> V01(DcaBotConfig c, DcaValidationContext context)
            => DcaConfigValidator.Evaluate(c, TestData.BtcPrice, TestData.BtcRules(), context).Issues.Where(i => i.Code == "V01").ToList();

        DcaBotConfig WithGate(EntryGateDefinition gate)
            => config with { Averaging = config.Averaging with { Condition = config.Averaging.Condition! with { Gate = gate } } };

        Assert.That(V01(config, app), Is.Empty);
        Assert.That(V01(config, DcaValidationContext.Default).Single().Message, Does.Contain("ohne Indikator-Daten würde der Bot nie nachkaufen"));
        Assert.That(V01(WithGate(new EntryGateDefinition { Kind = "MarketPhase" }), app).Single().Message,
            Is.EqualTo("Nachkauf-Bedingung: unbekannter Typ „MarketPhase“."));
        Assert.That(V01(WithGate(new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 135m).ToDefinition()), app).Single().Message,
            Does.StartWith("Nachkauf-Bedingung: "));

        var noAveraging = config with { Averaging = config.Averaging with { Count = 0, MaxActive = 1 } };
        var issue = V01(noAveraging, app).Single();
        Assert.That(issue.Message, Is.EqualTo("Eine Nachkauf-Bedingung braucht mittelwertbildende Orders."));
        Assert.That(issue.Fixes.Single().Apply(noAveraging).Averaging.Condition, Is.Null);
    }

    [Test]
    public void Editor_SetsAndRemovesTheCondition_PresetsKeepIt()
    {
        var editor = new DcaConfigEditor(TestData.Tv1(), new DcaEditorMarket(TestData.BtcPrice, TestData.BtcRules()),
            validation: DcaValidationContext.Default with { IndicatorsAvailable = true });

        editor.SetAveragingCondition(RsiBelow35, AveragingConditionMode.MarketAfterLevel);
        Assert.That(editor.AveragingConditionSpec, Is.EqualTo(RsiBelow35));
        Assert.That(editor.Config.Averaging.Condition!.Mode, Is.EqualTo(AveragingConditionMode.MarketAfterLevel));
        Assert.That(editor.Evaluation!.Issues.Where(i => i.Code == "V01"), Is.Empty);

        editor.ApplyPreset("MidTerm");
        Assert.That(editor.AveragingConditionSpec, Is.EqualTo(RsiBelow35), "a preset replaces the ladder, not the condition");

        editor.SetAveragingCondition(null, AveragingConditionMode.PlaceWhileTrue);
        Assert.That(editor.Config.Averaging.Condition, Is.Null);
        Assert.That(editor.AveragingConditionSpec, Is.Null);
    }

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, DcaBotStateSerializer.Options);

    /// <summary>RSI by close time, known from the close on.</summary>
    private sealed class RsiProvider(Func<DateTime, double> rsi) : IMarketContextProvider
    {
        public MarketContext GetContext(DateTime closeTime)
            => new(closeTime, MarketPhase.Unknown, new Dictionary<string, double> { [Rsi.Name] = rsi(closeTime) });

        public string Identity => "test";
    }
}
