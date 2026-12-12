using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Market;
using NUnit.Framework.Interfaces;
using static CryptoManager.Net.Bots.Tests.EngineHarness;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>
/// "Einstieg nach Level-Retest" (DCA-24, ARCHITEKTUR §9.8 E): constructed breakout/retest sequences at the week VWAP 80 000,
/// tolerance 0.1 % (touch up to 80 080). Every harness is also checked for S16/S17.
/// </summary>
public class LevelRetestTests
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

    private static readonly LevelRetestSettings Settings = new() { Families = [LevelFamily.VwapWeek], ValidCandles = 10 };

    private static MarketContext Week(double minute, double level = 80000)
        => new(At(minute), MarketPhase.Unknown, new Dictionary<string, double> { ["vwap(week)@1m"] = level });

    private static Candle Bar(double minute, decimal close, decimal? low = null, decimal? high = null)
        => new(At(minute - 1), close, high ?? close, low ?? close, close, 1m);

    /// <summary>Feeds closes into the pure step; the signal of each close.</summary>
    private static List<LevelRetestSignal?> Run(LevelRetestSettings settings, TradeDirection direction, params (decimal Close, decimal? Low, decimal? High)[] bars)
    {
        var state = new LevelRetestState();
        decimal? previous = null;
        var signals = new List<LevelRetestSignal?>();
        for (var i = 0; i < bars.Length; i++)
        {
            var (close, low, high) = bars[i];
            (state, _) = LevelRetest.Next(settings, direction, state, At(i + 1), Bar(i + 1, close, low, high), previous, null, Week(i + 1));
            signals.Add(state.Signal);
            previous = close;
        }

        return signals;
    }

    [Test]
    public void Breakout_ThenATouchWithACloseAbove_GivesTheSignal_Once()
    {
        var signals = Run(Settings, TradeDirection.Long,
            (79900m, null, null),          // below
            (80100m, null, null),          // breakout
            (80300m, 80200m, null),        // no touch (low 80 200 > 80 080)
            (80150m, 80060m, null),        // touch within 0.1 %, close above - retest
            (80150m, 80060m, null));       // no breakout pending any more
        Assert.That(signals.Select(s => s != null), Is.EqualTo(new[] { false, false, false, true, false }));
        Assert.That(signals[3], Is.EqualTo(new LevelRetestSignal(LevelFamily.VwapWeek, "vwap(week)@1m", 80000m, At(4))));
    }

    [Test]
    public void NoSignal_WithoutBreakout_WithoutRetest_AfterAFailure_OrTooLate()
    {
        Assert.That(Run(Settings, TradeDirection.Long, (80100m, null, null), (80150m, 80050m, null)), Has.All.Null, "no breakout from below seen");
        Assert.That(Run(Settings, TradeDirection.Long, (79900m, null, null), (80100m, null, null), (80400m, 80300m, null), (80500m, 80400m, null)),
            Has.All.Null, "never came back");
        Assert.That(Run(Settings, TradeDirection.Long, (79900m, null, null), (80100m, null, null), (79800m, null, null), (80150m, 80050m, null)),
            Has.All.Null, "closed back under 79 920 - the breakout failed; 80 150 after 79 800 is a new breakout, not a retest");
        Assert.That(Run(Settings, TradeDirection.Long, (79900m, null, null), (80100m, null, null), (79950m, 79950m, null)),
            Has.All.Null, "a close under the level (but within the tolerance) is no retest");

        var late = new List<(decimal, decimal?, decimal?)> { (79900m, null, null), (80100m, null, null) };
        late.AddRange(Enumerable.Repeat<(decimal, decimal?, decimal?)>((80500m, null, null), 10));
        late.Add((80150m, 80050m, null));
        Assert.That(Run(Settings, TradeDirection.Long, [.. late]), Has.All.Null, "11 candles after the breakout - beyond the 10 of the window");
    }

    [Test]
    public void Short_IsMirrored()
    {
        var signals = Run(Settings, TradeDirection.Short,
            (80100m, null, null),          // above
            (79900m, null, null),          // breakdown
            (79850m, null, 79940m));       // high touches 79 920 .. close below - retest
        Assert.That(signals.Select(s => s != null), Is.EqualTo(new[] { false, false, true }));
        Assert.That(Run(Settings, TradeDirection.Short, (80100m, null, null), (79900m, null, null), (79850m, null, 79900m)).Last(), Is.Null,
            "high 79 900 stays under 79 920 - no touch");
    }

    [Test]
    public void AnImpulsiveBreakout_NeedsTheMove()
    {
        var impulsive = Settings with { ImpulsePct = 1m };
        var state = new LevelRetestState();
        (state, var weak) = LevelRetest.Next(impulsive, TradeDirection.Long, state, At(2), Bar(2, 80100m), 79900m, 0.5m, Week(2));
        Assert.That(weak, Is.Empty, "rose 0.5 % - not impulsive");
        (state, var strong) = LevelRetest.Next(impulsive, TradeDirection.Long, new LevelRetestState(), At(2), Bar(2, 80100m), 79900m, 1.2m, Week(2));
        Assert.That(strong.Single().BrokenAt, Is.EqualTo(At(2)));
        Assert.That(state.Breakouts, Has.Count.EqualTo(1));
    }

    // ================================================================ engine

    private EngineHarness Harness(LevelRetestSettings? settings = null, DcaBotConfig? config = null)
    {
        var harness = new EngineHarness((config ?? TestData.Tv1()) with { Dynamics = new DynamicsSettings { LevelRetest = settings ?? Settings } });
        _harnesses.Add(harness);
        return harness;
    }

    private static IReadOnlyList<BotCommand> Candle(EngineHarness h, double minute, decimal close, decimal? low = null)
        => h.Send(new CandleClosed(At(minute), Bar(minute, close, low), Week(minute)));

    [Test]
    public void TheEngine_StartsOnlyAtTheRetest()
    {
        var h = Harness();
        Assert.That(Actions(h.Start(79900m)), Is.Not.Empty.And.All.Not.InstanceOf<PlaceOrder>());
        Assert.That(h.State.Gates.BlockingGates, Is.EqualTo("Kein Retest"));
        Assert.That(Journals(h.All, BotJournalEventType.GateBlocked).Last().Trace.Message,
            Is.EqualTo("Zyklusstart gesperrt: Kein Retest: Durchbruch und Retest an einem Level stehen aus"));

        Assert.That(Actions(Candle(h, 1, 79900m)).OfType<PlaceOrder>(), Is.Empty);
        var broken = Candle(h, 2, 80100m);
        Assert.That(Actions(broken).OfType<PlaceOrder>(), Is.Empty, "the breakout alone doesn't start");
        Assert.That(Journals(broken, BotJournalEventType.LevelRetest).Single().Trace.Message,
            Is.EqualTo("Durchbruch über Wochen-VWAP bei 80100 – wartet 10 Kerzen auf den Retest."));

        var retest = Candle(h, 3, 80150m, low: 80060m);
        Assert.That(Journals(retest, BotJournalEventType.LevelRetest).Single().Trace.Message, Is.EqualTo("Retest am Wochen-VWAP 80000 bestätigt – Start frei."));
        Assert.That(Actions(retest).OfType<PlaceOrder>().Single().Ref.ToString(), Is.EqualTo("1-B0r0"));
        Assert.That(h.Cycle.RetestLevel, Is.EqualTo(LevelFamily.VwapWeek));
        Assert.That(h.State.LevelRetest!.Signal, Is.Null, "used by the start");

        var filled = h.FillAtLimit("1-B0r0", 3.2);
        Assert.That(filled.OfType<CycleClosed>(), Is.Empty);
        var closed = h.Send(new PositionChangedExternally(At(4), 0m, null, ExternalChangeReason.StopLoss, 76000m, 0m));
        Assert.That(closed.OfType<CycleClosed>().Single().Summary.RetestLevel, Is.EqualTo(LevelFamily.VwapWeek));
        Assert.That(Actions(closed).OfType<PlaceOrder>(), Is.Empty, "the next cycle waits for the next retest");
    }

    [Test]
    public void WithoutTheBlock_TheRunStaysTheSame_TheValidatorAndTheOptimizer()
    {
        var plain = TestData.Tv1();
        Assert.That(DcaDynamics.RunHash(plain with { Dynamics = new DynamicsSettings { LevelRetest = Settings with { Enabled = false } } }),
            Is.EqualTo(DcaDynamics.RunHash(plain)));
        Assert.That(Gates.IndicatorGates.RequiredFeatures(plain with { Dynamics = new DynamicsSettings { LevelRetest = Settings } }).Select(f => f.Name),
            Is.EqualTo(new[] { "vwap(week)@1m" }));

        var context = new DcaValidationContext { IndicatorsAvailable = true };
        Assert.That(Errors(Settings), Is.Empty);
        Assert.That(Errors(Settings with { Families = [] }), Has.Some.Contains("Mindestens eine Level-Familie"));
        Assert.That(Errors(Settings with { ValidCandles = 0 }), Has.Some.Contains("Zeitfenster"));
        Assert.That(Errors(Settings with { ImpulsePct = 0m }), Has.Some.Contains("Impuls"));

        var slot = Optimization.DynamicsSlot.Of(plain with { Dynamics = new DynamicsSettings { LevelRetest = Settings with { ImpulsePct = 1m } } }).Single();
        Assert.That(slot.Dimensions.Select(d => d.Descriptor.Path), Is.EqualTo(new[]
        {
            "dynamics.levelRetest.enabled", "dynamics.levelRetest.validCandles", "dynamics.levelRetest.tolerancePct", "dynamics.levelRetest.impulsePct"
        }));
        Assert.That(slot.Dimensions[1].Values.Cast<decimal>(), Does.Contain(60m).And.Contain(720m).And.Contain(10m), "grid plus the template's value");

        List<string> Errors(LevelRetestSettings settings)
            => DcaConfigValidator.Evaluate(plain with { Dynamics = new DynamicsSettings { LevelRetest = settings } }, 80000m, TestData.BtcRules(), context).Issues
                .Where(i => i.Severity == ValidationSeverity.Error).Select(i => i.Message).ToList();
    }
}
