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
/// Take profit at a level with the RR start check (DCA-21, ARCHITEKTUR §9.8 B/C, tests §9.8 G 1–4). Every harness is
/// also checked for S16/S17.
/// </summary>
public class LevelTakeProfitTests
{
    private readonly List<EngineHarness> _harnesses = [];

    [TearDown]
    public void VerifyReplay()
    {
        if (TestContext.CurrentContext.Result.Outcome.Status == TestStatus.Passed)
        {
            foreach (var harness in _harnesses)
            {
                harness.VerifyDeterminismAndSnapshots();
            }
        }

        _harnesses.Clear();
    }

    private static readonly LevelTakeProfitSettings Settings = new() { Families = [LevelFamily.VwapWeek, LevelFamily.VwapMonth], MaxPct = 15m };

    /// <summary>TV-1 (Long, anchor 80 000, MO 1 at 78 800) with the stop loss 5 % under the CURRENT average - 76 000 with
    /// the base alone, so RR 2 needs a TP of 88 000.</summary>
    private static DcaBotConfig WithLevelTp(LevelTakeProfitSettings? settings = null)
    {
        var tv1 = TestData.Tv1();
        return tv1 with
        {
            StopLoss = tv1.StopLoss with { Reference = StopLossReference.AveragePrice },
            Dynamics = new DynamicsSettings { LevelTakeProfit = settings ?? Settings }
        };
    }

    private EngineHarness Harness(DcaBotConfig config)
    {
        var harness = new EngineHarness(config);
        _harnesses.Add(harness);
        return harness;
    }

    private static MarketContext Levels(double minute, double? week = null, double? month = null)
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

        return new MarketContext(At(minute), MarketPhase.Unknown, features);
    }

    private static IReadOnlyList<BotCommand> Candle(EngineHarness h, double minute, decimal close, MarketContext context)
        => h.Send(new CandleClosed(At(minute), new Candle(At(minute - 1), close, close, close, close, 1m), context));

    private static PlaceOrder TakeProfitOrder(IEnumerable<BotCommand> commands)
        => Actions(commands).OfType<PlaceOrder>().Single(o => o.Ref.Role == OrderRole.TakeProfit);

    /// <summary>Week VWAP 87 700 (TP 87 612.3: RR 1.90 with the base alone), month VWAP 90 000 (TP 89 910: RR 2.48).</summary>
    private EngineHarness InPosition(LevelTakeProfitSettings? settings = null)
    {
        var h = Harness(WithLevelTp(settings));
        h.Start(80000m);
        Candle(h, 1, 80000m, Levels(1, 87700, 90000));
        h.FillAtLimit("1-B0r0", 1.2);
        return h;
    }

    // ================================================================ §9.8 G 1: without the block

    [Test]
    public void WithoutTheBlock_EventsMetricsHashesAndRunKeysStayTheSame()
    {
        var plain = TestData.Tv1();
        var switchedOff = plain with { Dynamics = new DynamicsSettings { LevelTakeProfit = Settings with { Enabled = false } } };
        Assert.That(DcaDynamics.RunHash(switchedOff), Is.EqualTo(DcaDynamics.RunHash(plain)));
        Assert.That(DcaConfigSchema.ToCanonicalJson(plain), Does.Not.Contain("levelTakeProfit"));
        Assert.That(IndicatorGates.RequiredFeatures(switchedOff), Is.Empty);

        var candles = BacktestData.Synthetic(days: 2);
        var settings = new BacktestSettings { FundingMode = FundingMode.Off };
        var a = BacktestRunner.Run(plain, candles, null, TestData.BtcRules(), settings);
        var b = BacktestRunner.Run(switchedOff, candles, null, TestData.BtcRules(), settings);
        Assert.That(BacktestData.Json(b with { Info = b.Info with { ConfigHash = a.Info.ConfigHash } }), Is.EqualTo(BacktestData.Json(a)));
        Assert.That(a.Metrics.LevelTakeProfits, Is.Null);
        Assert.That(BacktestResultSerializer.SerializeMetrics(a.Metrics), Does.Not.Contain("level"));
    }

    // ================================================================ §9.8 G 2: TP at the nearest level, re-chosen after a fill

    [Test]
    public void TheTakeProfit_SitsBeforeTheNearestLevelWithRrTwo_AndMovesToANearerOneAfterAnAveragingFill()
    {
        var h = Harness(WithLevelTp());
        h.Start(80000m);
        var started = Candle(h, 1, 80000m, Levels(1, 87700, 90000));
        Assert.That(Actions(started).OfType<PlaceOrder>().Single().Ref.ToString(), Is.EqualTo("1-B0r0"), "the month VWAP gives RR ≥ 2 - the cycle starts");

        var filled = h.FillAtLimit("1-B0r0", 1.2);
        Assert.That(Actions(filled), Does.Contain(new SetPositionStop(PositionStopKind.StopLoss, 76000m)));
        Assert.That(TakeProfitOrder(filled), Is.EqualTo(Limit("1-T0r0", OrderSide.Sell, 89910m, 0.003m, reduceOnly: true)),
            "0.1 % before the month VWAP; the week VWAP's RR is 1.90");
        Assert.That(Journals(filled, BotJournalEventType.TakeProfitUpdated).Single().Trace.Message, Is.EqualTo("Take Profit bei 89910 (Monats-VWAP, RR 2.5)."));
        Assert.That(h.Cycle.StartLevel, Is.EqualTo(new LevelTarget(LevelFamily.VwapMonth, "vwap(month)@1m", 90000m, 89910m, 2.48m)));

        // MO 1 at 78 800: average 79 520, stop 75 544 - the week VWAP now gives RR 2.04 and is nearer.
        var averaged = h.FillAtLimit("1-M1r0", 2);
        Assert.That(TakeProfitOrder(averaged), Is.EqualTo(Limit("1-T0r1", OrderSide.Sell, 87612.3m, 0.005m, reduceOnly: true)));
        Assert.That(Actions(averaged), Does.Contain(Cancel("1-T0r0")));
        Assert.That(h.Cycle.TakeProfitLevel, Is.EqualTo(new LevelTarget(LevelFamily.VwapWeek, "vwap(week)@1m", 87700m, 87612.3m, 2.04m)));

        var closed = h.FillAtLimit("1-T0r1", 30);
        var summary = closed.OfType<CycleClosed>().Single().Summary;
        Assert.That(summary.TakeProfitLevel, Is.EqualTo(LevelFamily.VwapWeek));
        Assert.That(summary.StartRr, Is.EqualTo(2.48m));
    }

    // ================================================================ §9.8 G 3: no level with RR ≥ 2

    [Test]
    public void NoLevelWithRrTwo_BlocksTheStart_WithTheGateRrTooSmall()
    {
        var h = Harness(WithLevelTp());
        h.Start(80000m);
        var blocked = Candle(h, 1, 80000m, Levels(1, week: 87700));
        Assert.That(Actions(blocked), Is.Empty);
        Assert.That(h.State.Gates.BlockingGates, Is.EqualTo("RR zu klein"));
        Assert.That(Journals(h.All, BotJournalEventType.GateBlocked).Last().Trace.Message,
            Is.EqualTo("Zyklusstart gesperrt: RR zu klein: kein Level mit RR ≥ 2"));

        // The month VWAP appears: RR 2.48 - the gate opens.
        var open = Candle(h, 2, 80000m, Levels(2, 87700, 90000));
        Assert.That(Actions(open).OfType<PlaceOrder>().Single().Ref.ToString(), Is.EqualTo("1-B0r0"));
        Assert.That(Journals(open, BotJournalEventType.GateOpened), Has.Count.EqualTo(1));
    }

    [Test]
    public void NoLevelWithRrTwo_AndThePercentFallback_StartsWithThePercentageTakeProfit()
    {
        var h = Harness(WithLevelTp(Settings with { Fallback = LevelFallback.Percent }));
        var started = h.Start(80000m);
        Assert.That(Actions(started).OfType<PlaceOrder>().Single().Ref.ToString(), Is.EqualTo("1-B0r0"), "no start check with the fallback");
        Candle(h, 1, 80000m, Levels(1, week: 87700));

        var filled = h.FillAtLimit("1-B0r0", 1.2);
        Assert.That(TakeProfitOrder(filled).Price, Is.EqualTo(80800m), "TV-1's 1 %");
        Assert.That(Journals(filled, BotJournalEventType.TakeProfitUpdated).Select(j => j.Trace.Message),
            Is.EqualTo(new[] { "Kein Level mit RR ≥ 2 – Take Profit in Prozent wie ohne „TP am Level“.", "Take Profit bei 80800." }));
        Assert.That(h.Cycle.StartLevel, Is.Null);

        // A level appears later: the TP moves there.
        var later = Candle(h, 2, 80000m, Levels(2, 87700, 90000));
        Assert.That(TakeProfitOrder(later).Price, Is.EqualTo(89910m));
    }

    // ================================================================ §9.8 G 4: a wandering level

    [Test]
    public void AJumpingLevel_IsFollowedByAtMostTheStepPerCandle_AndFrozenNearThePrice()
    {
        var h = InPosition();
        Assert.That(h.Cycle.TakeProfitPrice, Is.EqualTo(89910m));

        // The month VWAP jumps to 92 000 (TP 91 908): 0.5 % per candle away from the price.
        var first = Candle(h, 2, 80000m, Levels(2, month: 92000));
        Assert.That(TakeProfitOrder(first).Price, Is.EqualTo(90359.5m), "89 910 + 0.5 %, rounded towards the price");
        var second = Candle(h, 3, 80000m, Levels(3, month: 92000));
        Assert.That(TakeProfitOrder(second).Price, Is.EqualTo(90811.2m));

        // The price 0.23 % under the TP: frozen, whatever the level does.
        Assert.That(Actions(Candle(h, 4, 90600m, Levels(4, month: 92000))), Is.Empty);
        Assert.That(Actions(Candle(h, 5, 90600m, Levels(5, month: 91000))), Is.Empty);
        Assert.That(h.Cycle.TakeProfitPrice, Is.EqualTo(90811.2m));

        // Back down: a move of less than 0.05 % is no move.
        Assert.That(Actions(Candle(h, 6, 80000m, Levels(6, month: 90860))), Is.Empty, "TP 90 769.1 - only 0.046 % away");
        Assert.That(TakeProfitOrder(Candle(h, 7, 80000m, Levels(7, month: 90000))).Price, Is.EqualTo(89910m), "towards the price at once");
    }

    [Test]
    public void TheStartCheck_UsesTheBaseOrderAlone_TheSelectionIsPure()
    {
        var context = Levels(1, 87700, 90000);
        var target = LevelTakeProfit.Select(Settings, TradeDirection.Long, context, 80000m, 76000m, 80000m, 0.1m);
        Assert.That(target, Is.EqualTo(new LevelTarget(LevelFamily.VwapMonth, "vwap(month)@1m", 90000m, 89910m, 2.48m)));
        Assert.That(LevelTakeProfit.Select(Settings with { RrMin = 1.5m }, TradeDirection.Long, context, 80000m, 76000m, 80000m, 0.1m)!.Family,
            Is.EqualTo(LevelFamily.VwapWeek), "RR 1.5: the nearer week VWAP");
        Assert.That(LevelTakeProfit.Select(Settings with { MaxPct = 10m }, TradeDirection.Long, context, 80000m, 76000m, 80000m, 0.1m), Is.Null,
            "90 000 is 12.5 % away");
        Assert.That(LevelTakeProfit.Select(Settings, TradeDirection.Long, context, 80000m, 76000m, 88000m, 0.1m)!.Family, Is.EqualTo(LevelFamily.VwapMonth),
            "a level the price is already beyond is no target");

        // Short mirrored: levels below, stop above.
        var shortContext = Levels(1, 72300, 70000);
        Assert.That(LevelTakeProfit.Select(Settings, TradeDirection.Short, shortContext, 80000m, 84000m, 80000m, 0.1m),
            Is.EqualTo(new LevelTarget(LevelFamily.VwapMonth, "vwap(month)@1m", 70000m, 70070m, 2.48m)));
    }

    // ================================================================ validator and optimizer

    [Test]
    public void TheValidator_WantsStopLossRegularTakeProfitFamiliesFeesAndIndicators()
    {
        var context = new DcaValidationContext { IndicatorsAvailable = true };
        Assert.That(Errors(WithLevelTp(), context), Is.Empty);

        var noStop = WithLevelTp() with { StopLoss = TestData.Tv1().StopLoss with { Enabled = false } };
        var issue = DcaConfigValidator.Evaluate(noStop, 80000m, TestData.BtcRules(), context).Issues.Single(i => i.Message.StartsWith("TP am Level braucht den Stop Loss"));
        Assert.That(Errors(issue.Fixes.Single().Apply(noStop), context), Is.Empty, "the fix switches the stop loss on");

        var trailing = WithLevelTp() with { TakeProfit = new TakeProfitSettings { Mode = TakeProfitMode.Trailing, TrailingActivationPct = 1m, TrailingDeviationPct = 0.3m } };
        Assert.That(Errors(trailing, context), Has.Some.StartsWith("TP am Level braucht den regulären Take Profit"));
        Assert.That(Errors(WithLevelTp(Settings with { Families = [] }), context), Has.Some.Contains("Mindestens eine Level-Familie"));
        Assert.That(Errors(WithLevelTp(Settings with { MinPct = 0.04m }), context), Has.Some.Contains("deckt die Gebühren für Ein- und Ausstieg (0.04 %) nicht"));
        Assert.That(Errors(WithLevelTp(Settings with { RrMin = 0m }), context), Has.Some.StartsWith("Mindest-RR"));
        Assert.That(Errors(WithLevelTp(), DcaValidationContext.Default), Has.Some.StartsWith("TP am Level wird hier noch nicht unterstützt"));

        static List<string> Errors(DcaBotConfig config, DcaValidationContext context)
            => DcaConfigValidator.Evaluate(config, 80000m, TestData.BtcRules(), context).Issues
                .Where(i => i.Severity == ValidationSeverity.Error).Select(i => i.Message).ToList();
    }

    [Test]
    public void TheOptimizer_SearchesBufferRrAndTheTemplatesFamilies()
    {
        Assert.That(Optimization.DynamicsSlot.Of(TestData.Tv1()), Is.Empty);

        var template = WithLevelTp();
        var slot = Optimization.DynamicsSlot.Of(template).Single();
        Assert.That(slot.Dimensions.Select(d => d.Descriptor.Path), Is.EqualTo(new[]
        {
            "dynamics.levelTakeProfit.enabled", "dynamics.levelTakeProfit.bufferPct", "dynamics.levelTakeProfit.rrMin",
            "dynamics.levelTakeProfit.family.vwapWeek", "dynamics.levelTakeProfit.family.vwapMonth"
        }));
        Assert.That(slot.Dimensions[2].Values, Is.EqualTo(new object[] { 1.5m, 1.75m, 2m, 2.25m, 2.5m, 2.75m, 3m }));

        var indices = slot.IndicesOf(template.Dynamics);
        Assert.That(slot.Apply(template.Dynamics!, indices).LevelTakeProfit, Is.EqualTo(template.Dynamics!.LevelTakeProfit)
            .Using<LevelTakeProfitSettings>((a, b) => DcaConfigSchema.ToCanonicalJson(template with { Dynamics = new DynamicsSettings { LevelTakeProfit = a } })
                                                    == DcaConfigSchema.ToCanonicalJson(template with { Dynamics = new DynamicsSettings { LevelTakeProfit = b } })));

        var monthOnly = slot.Apply(template.Dynamics!, [1, 0, 0, 0, 1]).LevelTakeProfit!;
        Assert.That(monthOnly.Families, Is.EqualTo(new[] { LevelFamily.VwapMonth }));
        Assert.That(monthOnly.RrMin, Is.EqualTo(1.5m));
        Assert.That(slot.Apply(template.Dynamics!, [1, 0, 0, 0, 0]).LevelTakeProfit!.Families, Is.EqualTo(new[] { LevelFamily.VwapWeek }),
            "never without a family");
    }

    // ================================================================ metrics

    [Test]
    public void Backtest_ARunUpToTheLevel_CountsTheHitPerFamily()
    {
        // Flat at 100 for 10 minutes, then +0.2 % a minute past 106.
        var candles = new List<Candle>();
        var price = 100m;
        for (var i = 0; i < 50; i++)
        {
            var next = i < 10 ? 100m : Math.Round(price * 1.002m, 2);
            candles.Add(new Candle(T0.AddMinutes(i), price, Math.Max(price, next), Math.Min(price, next), next, 10m));
            price = next;
        }

        var series = CandleSeries.Create(candles, TimeSpan.FromMinutes(1));
        var tv1 = TestData.Tv1();
        var config = tv1 with
        {
            BaseOrder = tv1.BaseOrder with { OrderType = DcaOrderType.Market, Margin = 100m },
            StopLoss = tv1.StopLoss with { Reference = StopLossReference.AveragePrice, Pct = 2m },
            Dynamics = new DynamicsSettings { LevelTakeProfit = new LevelTakeProfitSettings { Families = [LevelFamily.VwapMonth] } }
        };
        var provider = new ConstantProvider(new Dictionary<string, double> { ["vwap(month)@1m"] = 106 });
        var result = BacktestRunner.Run(config, series, null, TestData.BtcRules(), new BacktestSettings { FundingMode = FundingMode.Off, SlippageBps = 0m },
            provider);

        Assert.That(result.Cycles[0].Reason, Is.EqualTo(CloseReason.TakeProfit));
        Assert.That(result.Fills.Last().Price, Is.EqualTo(105.8m), "106 − 0.1 %, rounded down to the tick");
        Assert.That(result.Metrics.LevelTakeProfits, Is.EqualTo(new[] { new LevelHitStatistic(LevelFamily.VwapMonth, 1, 1) }));
        Assert.That(result.Metrics.PercentTakeProfitCycles, Is.EqualTo(0));
        Assert.That(result.Metrics.AverageStartRr, Is.EqualTo(2.9m));
        Assert.That(IndicatorGates.RequiredFeatures(config).Select(f => f.Name), Is.EqualTo(new[] { "vwap(month)@1m" }));
    }

    private sealed class ConstantProvider(IReadOnlyDictionary<string, double> features) : IMarketContextProvider
    {
        public MarketContext GetContext(DateTime closeTime) => new(closeTime, MarketPhase.Unknown, features);
    }
}
