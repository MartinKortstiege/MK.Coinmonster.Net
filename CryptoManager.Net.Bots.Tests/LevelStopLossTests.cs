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
/// Stop loss at a level and break-even (DCA-22, ARCHITEKTUR §9.8 C/D, tests §9.8 G 5–8; G 7 is in LevelFeatureTests).
/// TV-1 (Long, anchor 80 000, MOs at 78 800 / 77 360 / 75 632, max. weighted average 77 684). Every harness is also
/// checked for S16/S17 (G 8: snapshot after the break-even).
/// </summary>
public class LevelStopLossTests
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

    private static readonly LevelStopLossSettings Settings = new() { Families = [LevelFamily.VwapWeek, LevelFamily.VwapMonth] };

    /// <summary>TV-1 with the stop at a level; the TP far away (10 %) so the break-even comes first.</summary>
    private static DcaBotConfig WithLevelSl(LevelStopLossSettings? settings = null, LevelTakeProfitSettings? levelTp = null)
    {
        var tv1 = TestData.Tv1();
        return tv1 with
        {
            TakeProfit = tv1.TakeProfit with { Pct = 10m },
            Dynamics = new DynamicsSettings { LevelStopLoss = settings ?? Settings, LevelTakeProfit = levelTp }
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

    /// <summary>Week VWAP 74 000 behind the ladder (stop 73 852), month VWAP 76 000 inside it (not a stop).</summary>
    private EngineHarness InPosition(LevelStopLossSettings? settings = null)
    {
        var h = Harness(WithLevelSl(settings));
        h.Start(80000m);
        Candle(h, 1, 80000m, Levels(1, 74000, 76000));
        h.FillAtLimit("1-B0r0", 1.2);
        return h;
    }

    // ================================================================ §9.8 G 5: the stop behind the level, never further away

    [Test]
    public void TheStop_SitsBehindTheNearestLevelBehindTheLadder_AndOnlyMovesUp()
    {
        var h = Harness(WithLevelSl());
        h.Start(80000m);
        var started = Candle(h, 1, 80000m, Levels(1, 74000, 76000));
        Assert.That(Actions(started).OfType<PlaceOrder>().Single().Ref.ToString(), Is.EqualTo("1-B0r0"));

        var filled = h.FillAtLimit("1-B0r0", 1.2);
        Assert.That(Actions(filled), Does.Contain(new SetPositionStop(PositionStopKind.StopLoss, 73852m)), "74 000 − 0.2 %; the month VWAP lies inside the ladder");
        Assert.That(Journals(filled, BotJournalEventType.StopLossUpdated).Single().Trace.Message, Is.EqualTo("Stop Loss bei 73852 (unter Wochen-VWAP)."));
        Assert.That(h.Cycle.StopLossLevel, Is.EqualTo(new LevelStop(LevelFamily.VwapWeek, "vwap(week)@1m", 74000m, 73852m)));
        Assert.That(Actions(filled).OfType<PlaceOrder>().Count(o => o.Ref.Role == OrderRole.Averaging), Is.EqualTo(3), "the whole ladder lies above the stop");

        Assert.That(Actions(Candle(h, 2, 79000m, Levels(2, 73000, 76000))), Is.Empty, "the level fell - the stop stays");
        Assert.That(h.Cycle.StopLossPrice, Is.EqualTo(73852m));
        var up = Candle(h, 3, 79000m, Levels(3, 74500, 76000));
        Assert.That(Actions(up), Is.EqualTo(new BotCommand[] { new SetPositionStop(PositionStopKind.StopLoss, 74351m) }), "the level rose - the stop follows");

        // An averaging fill doesn't pull a level stop to the percentage.
        var averaged = h.FillAtLimit("1-M1r0", 4);
        Assert.That(Actions(averaged).OfType<SetPositionStop>(), Is.Empty);
    }

    [Test]
    public void NoLevelBehindTheLadder_BlocksTheStart_OrUsesThePercentageStop()
    {
        var h = Harness(WithLevelSl());
        h.Start(80000m);
        Assert.That(Actions(Candle(h, 1, 80000m, Levels(1, month: 76000))), Is.Empty);
        Assert.That(h.State.Gates.BlockingGates, Is.EqualTo("Kein SL-Level"));
        Assert.That(Journals(h.All, BotJournalEventType.GateBlocked).Last().Trace.Message,
            Is.EqualTo("Zyklusstart gesperrt: Kein SL-Level: kein Level hinter der Leiter innerhalb 10 % und vor der Liquidation"));
        Assert.That(Actions(Candle(h, 2, 80000m, Levels(2, month: 69000))), Is.Empty, "11.2 % under the max. weighted average - too far");

        var percent = Harness(WithLevelSl(Settings with { Fallback = LevelFallback.Percent }));
        Assert.That(Actions(percent.Start(80000m)).OfType<PlaceOrder>().Single().Ref.ToString(), Is.EqualTo("1-B0r0"));
        Candle(percent, 1, 80000m, Levels(1, month: 76000));
        var filled = percent.FillAtLimit("1-B0r0", 1.2);
        Assert.That(Actions(filled), Does.Contain(new SetPositionStop(PositionStopKind.StopLoss, 73799.8m)), "TV-1: 5 % under the max. weighted average");
        Assert.That(Journals(filled, BotJournalEventType.StopLossUpdated).First().Trace.Message,
            Is.EqualTo("Kein Level hinter der Leiter – Stop Loss in Prozent wie ohne „SL am Level“."));
    }

    [Test]
    public void TheRrStartCheck_CountsWithTheLevelStop()
    {
        // Stop 73 852 (risk 6 148): a TP at 89 910 is RR 1.61, at 92 907 RR 2.10.
        var levelTp = new LevelTakeProfitSettings { Families = [LevelFamily.PocWeek], MaxPct = 20m };
        var h = Harness(WithLevelSl(levelTp: levelTp));
        h.Start(80000m);
        var context = new Dictionary<string, double> { ["vwap(week)@1m"] = 74000, ["poc(week)@1m"] = 90000 };
        Assert.That(Actions(Candle(h, 1, 80000m, new MarketContext(At(1), MarketPhase.Unknown, context))), Is.Empty);
        Assert.That(h.State.Gates.BlockingGates, Is.EqualTo("RR zu klein"));

        context = new Dictionary<string, double>(context) { ["poc(week)@1m"] = 93000 };
        Assert.That(Actions(Candle(h, 2, 80000m, new MarketContext(At(2), MarketPhase.Unknown, context))).OfType<PlaceOrder>().Single().Ref.ToString(),
            Is.EqualTo("1-B0r0"));
    }

    // ================================================================ §9.8 G 6: break-even at RR 1:1

    [Test]
    public void AtRrOne_WithoutALevelBetween_TheStopGoesToBreakEven_TheMosGo_AndAStopExitIsNoLoss()
    {
        var h = InPosition();

        // Risk 6 148: RR 1 at 86 148. Break-even 80 000 · (1 + 0.02 % entry fee + 0.055 % taker + 0.1 %) = 80 140.
        Assert.That(Actions(Candle(h, 2, 86100m, Levels(2, 74000, 76000))), Is.Empty, "RR 0.99");
        var breakEven = Candle(h, 3, 86200m, Levels(3, 74000, 76000));
        Assert.That(Actions(breakEven), Is.EqualTo(new BotCommand[]
        {
            Cancel("1-M1r0"), Cancel("1-M2r0"), Cancel("1-M3r0"),
            new SetPositionStop(PositionStopKind.StopLoss, 80140m)
        }));
        Assert.That(Journals(breakEven, BotJournalEventType.BreakEvenSet).Single().Trace.Message,
            Is.EqualTo("SL auf Einstand 80140 (RR 1:1, kein Level dazwischen). MO 1, 2, 3 entfallen."));
        Assert.That(h.Cycle.BreakEvenPrice, Is.EqualTo(80140m));

        var fee = 0.003m * 80140m * TestData.BtcRules().TakerFeeRate;
        var stopped = h.Send(new PositionChangedExternally(At(4.5), 0m, null, ExternalChangeReason.StopLoss, 80140m, fee));
        var summary = stopped.OfType<CycleClosed>().Single().Summary;
        Assert.That(summary.Reason, Is.EqualTo(CloseReason.StopLoss));
        Assert.That(summary.BreakEven, Is.True);
        Assert.That(summary.NetPnl, Is.GreaterThanOrEqualTo(0m), "a stop exit after the break-even is no loss after fees");
        Assert.That(summary.StopLossLevel, Is.EqualTo(LevelFamily.VwapWeek));
    }

    [Test]
    public void AtRrOne_TheStopGoesUnderTheHighestUsableLevel_NotOneTooCloseToThePrice_AndOnlyUp()
    {
        var h = InPosition();

        // Month VWAP 86 150 (stop 85 977.7) is within 0.3 % of 86 200 - skipped; the week VWAP 83 000 takes it.
        var breakEven = Candle(h, 2, 86200m, Levels(2, 83000, 86150));
        Assert.That(Actions(breakEven).OfType<SetPositionStop>().Single(), Is.EqualTo(new SetPositionStop(PositionStopKind.StopLoss, 82834m)));
        Assert.That(Journals(breakEven, BotJournalEventType.BreakEvenSet).Single().Trace.Message,
            Is.EqualTo("SL unter Wochen-VWAP 82834 (RR 1:1). MO 1, 2, 3 entfallen."));

        Assert.That(Actions(Candle(h, 3, 85000m, Levels(3, 81000, 82000))).OfType<SetPositionStop>(), Is.Empty, "the levels fell - the stop stays");
        Assert.That(h.Cycle.StopLossPrice, Is.EqualTo(82834m));

        // The price ran on: the month VWAP 88 000 (stop 87 824) is now usable - the stop follows at the candle close.
        var trailed = Candle(h, 4, 90000m, Levels(4, 83000, 88000));
        Assert.That(Actions(trailed), Is.EqualTo(new BotCommand[] { new SetPositionStop(PositionStopKind.StopLoss, 87824m) }));
        Assert.That(Journals(trailed, BotJournalEventType.StopLossUpdated).Single().Trace.Message, Is.EqualTo("Stop Loss bei 87824 (nachgezogen unter Monats-VWAP)."));
        Assert.That(h.Cycle.TrailLevel!.Family, Is.EqualTo(LevelFamily.VwapMonth));
    }

    [Test]
    public void WithoutTheBreakEven_TheLevelStopStaysBehindTheLadder()
    {
        var h = InPosition(Settings with { BreakEven = new BreakEvenSettings { Enabled = false } });
        Assert.That(Actions(Candle(h, 2, 87000m, Levels(2, 74000, 76000))), Is.Empty);
        Assert.That(h.Cycle.BreakEvenPrice, Is.Null);
    }

    // ================================================================ §9.8 G 1, validator, optimizer, metrics

    [Test]
    public void WithoutTheBlock_TheRunStaysTheSame_AndTheValidatorWantsTheRegularStop()
    {
        var plain = TestData.Tv1();
        Assert.That(DcaDynamics.RunHash(plain with { Dynamics = new DynamicsSettings { LevelStopLoss = Settings with { Enabled = false } } }),
            Is.EqualTo(DcaDynamics.RunHash(plain)));

        var context = new DcaValidationContext { IndicatorsAvailable = true };
        Assert.That(Errors(WithLevelSl(), context), Is.Empty);
        var noStop = WithLevelSl() with { StopLoss = TestData.Tv1().StopLoss with { Enabled = false } };
        var issue = DcaConfigValidator.Evaluate(noStop, 80000m, TestData.BtcRules(), context).Issues.Single(i => i.Message.StartsWith("SL am Level braucht"));
        Assert.That(Errors(issue.Fixes.Single().Apply(noStop), context), Is.Empty);
        Assert.That(Errors(WithLevelSl(Settings with { BufferPct = 0m }), context), Has.Some.Contains("Puffer hinter dem Level"));
        Assert.That(Errors(WithLevelSl(Settings with { Families = [] }), context), Has.Some.Contains("Mindestens eine Level-Familie"));
        Assert.That(DcaConfigValidator.Evaluate(WithLevelSl(Settings with { MaxPct = 20m }), 80000m, TestData.BtcRules(), context).Issues
            .Select(i => i.Message), Has.Some.Contains("reicht hinter die Liquidation"));

        static List<string> Errors(DcaBotConfig config, DcaValidationContext context)
            => DcaConfigValidator.Evaluate(config, 80000m, TestData.BtcRules(), context).Issues
                .Where(i => i.Severity == ValidationSeverity.Error).Select(i => i.Message).ToList();
    }

    [Test]
    public void TheOptimizer_SearchesBufferMaxDistanceTriggerAndGap()
    {
        var slot = Optimization.DynamicsSlot.Of(WithLevelSl()).Single();
        Assert.That(slot.Dimensions.Select(d => d.Descriptor.Path), Is.EqualTo(new[]
        {
            "dynamics.levelStopLoss.enabled", "dynamics.levelStopLoss.bufferPct", "dynamics.levelStopLoss.maxPct",
            "dynamics.levelStopLoss.breakEven.triggerRr", "dynamics.levelStopLoss.breakEven.minGapPct", "dynamics.levelStopLoss.ladder"
        }));
        Assert.That(slot.Dimensions[^1].Values, Is.EqualTo(new object[] { LevelLadder.Fixed, LevelLadder.ToLevel }), "Y8: the ladder as a dimension");
        var toLevel = slot.Apply(new DynamicsSettings(), [1, 0, 0, 0, 0, 1]);
        Assert.That(toLevel.LevelStopLoss!.Ladder, Is.EqualTo(LevelLadder.ToLevel));
        Assert.That(slot.IndicesOf(toLevel)[^1], Is.EqualTo(1));
        Assert.That(slot.Dimensions[3].Values.Cast<decimal>().First(), Is.EqualTo(0.7m));
        Assert.That(slot.Dimensions[3].Values.Cast<decimal>().Last(), Is.EqualTo(1.5m));
        Assert.That(IndicatorGates.RequiredFeatures(WithLevelSl()).Select(f => f.Name), Is.EqualTo(new[] { "vwap(month)@1m", "vwap(week)@1m" }));
    }

    [Test]
    public void Backtest_ARunUpAndBack_ExitsOnTheBreakEvenWithAProfit()
    {
        // Flat at 100, up 0.2 % a minute to ~112, then down 0.3 % a minute.
        var candles = new List<Candle>();
        var price = 100m;
        for (var i = 0; i < 120; i++)
        {
            var next = i < 10 ? 100m : i < 66 ? Math.Round(price * 1.002m, 2) : Math.Round(price * 0.997m, 2);
            candles.Add(new Candle(T0.AddMinutes(i), price, Math.Max(price, next), Math.Min(price, next), next, 10m));
            price = next;
        }

        var tv1 = TestData.Tv1();
        var config = tv1 with
        {
            BaseOrder = tv1.BaseOrder with { OrderType = DcaOrderType.Market, Margin = 100m },
            TakeProfit = tv1.TakeProfit with { Pct = 30m },
            Dynamics = new DynamicsSettings { LevelStopLoss = new LevelStopLossSettings { Families = [LevelFamily.VwapWeek] } }
        };
        var provider = new ConstantProvider(new Dictionary<string, double> { ["vwap(week)@1m"] = 93 });
        var result = BacktestRunner.Run(config, CandleSeries.Create(candles, TimeSpan.FromMinutes(1)), null, TestData.BtcRules(),
            new BacktestSettings { FundingMode = FundingMode.Off }, provider);

        Assert.That(result.Cycles[0].Reason, Is.EqualTo(CloseReason.StopLoss));
        Assert.That(result.Cycles[0].BreakEven, Is.True);
        Assert.That(result.Cycles[0].NetPnl, Is.GreaterThan(0m), "stopped on the break-even (with slippage) after a run-up");
        Assert.That(result.Metrics.BreakEvens, Is.EqualTo(1));
        Assert.That(result.Metrics.BreakEvenExits, Is.EqualTo(1));
        Assert.That(result.Metrics.BreakEvenExitPnl, Is.EqualTo(result.Cycles[0].NetPnl));
        Assert.That(result.Metrics.StopLossLevels, Is.EqualTo(new[] { new LevelHitStatistic(LevelFamily.VwapWeek, 1, 0) }), "not stopped at the level");
    }

    private sealed class ConstantProvider(IReadOnlyDictionary<string, double> features) : IMarketContextProvider
    {
        public MarketContext GetContext(DateTime closeTime) => new(closeTime, MarketPhase.Unknown, features);
    }
}
