using System.Text.Json;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Gates;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Tests;

public class IndicatorGateTests
{
    private static readonly FeatureDefinition Rsi = FeatureDefinition.Parse("rsi(14)@1h");
    private static readonly FeatureDefinition Ema = FeatureDefinition.Parse("ema(200)@4h");
    private static readonly FeatureDefinition MacdLine = FeatureDefinition.Parse("macd(12,26,9).line@1h");
    private static readonly FeatureDefinition MacdSignal = FeatureDefinition.Parse("macd(12,26,9).signal@1h");

    private static GateContext Context(decimal close, params (string Name, double Value)[] features)
        => new(EngineHarness.T0, close, [new CloseSample(EngineHarness.T0, close)],
            new MarketContext(EngineHarness.T0, MarketPhase.Unknown, features.ToDictionary(f => f.Name, f => f.Value)));

    private static GateDecision Evaluate(IndicatorGateSpec spec, GateContext context) => spec.CreateGate().Evaluate(context);

    [Test]
    public void Threshold_OpenBlockedOrNotAvailable_WithStableReasons()
    {
        var spec = new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 35m);

        Assert.That(spec.Text, Is.EqualTo("rsi(14)@1h < 35"));
        Assert.That(Evaluate(spec, Context(100m, (Rsi.Name, 30))), Is.EqualTo(GateDecision.Open(spec.Text, "rsi(14)@1h < 35: erfüllt")));
        Assert.That(Evaluate(spec, Context(100m, (Rsi.Name, 35))), Is.EqualTo(GateDecision.Blocked(spec.Text, "rsi(14)@1h < 35: nicht erfüllt")));
        Assert.That(Evaluate(spec, Context(100m, (Rsi.Name, 41.7))).Reason, Is.EqualTo("rsi(14)@1h < 35: nicht erfüllt"), "no value in the reason");
        Assert.That(Evaluate(spec, Context(100m)).Reason, Is.EqualTo("rsi(14)@1h < 35: Indikator nicht verfügbar"));
        Assert.That(Evaluate(spec, new GateContext(EngineHarness.T0, 100m, [], null)).Status, Is.EqualTo(GateStatus.Blocked), "no context = no start");

        Assert.That(Evaluate(spec with { Operator = ComparisonOperator.LessOrEqual }, Context(100m, (Rsi.Name, 35))).Status, Is.EqualTo(GateStatus.Open));
        Assert.That(Evaluate(spec with { Operator = ComparisonOperator.GreaterThan, Value = 70m }, Context(100m, (Rsi.Name, 70.01))).Status, Is.EqualTo(GateStatus.Open));
        Assert.That(Evaluate(spec with { Operator = ComparisonOperator.GreaterOrEqual, Value = 70m }, Context(100m, (Rsi.Name, 69.99))).Status, Is.EqualTo(GateStatus.Blocked));
    }

    [Test]
    public void PriceVsIndicator_ComparesTheLastClose()
    {
        var below = new PriceVsIndicatorSpec(Ema, Side.Below);

        Assert.That(below.Text, Is.EqualTo("Kurs unter ema(200)@4h"));
        Assert.That(Evaluate(below, Context(79_000m, (Ema.Name, 80_000))).Status, Is.EqualTo(GateStatus.Open));
        Assert.That(Evaluate(below, Context(81_000m, (Ema.Name, 80_000))).Status, Is.EqualTo(GateStatus.Blocked));
        Assert.That(Evaluate(below with { Position = Side.Above }, Context(81_000m, (Ema.Name, 80_000))).Status, Is.EqualTo(GateStatus.Open));
    }

    [Test]
    public void Cross_WithinTheLastNCandles_AndStillOnThatSide()
    {
        var spec = new IndicatorCrossSpec(MacdLine, Side.Above, MacdSignal, null, 3);
        Assert.That(spec.Text, Is.EqualTo("macd(12,26,9).line@1h kreuzt über macd(12,26,9).signal@1h (3 Kerzen)"));
        Assert.That(spec.RequiredFeatures.Select(f => f.Name), Has.Member("macd(12,26,9).line@1h[3]").And.Member("macd(12,26,9).signal@1h[0]".Replace("[0]", "")));

        // Line minus signal at lags 0 (now), 1, 2, 3.
        GateDecision At(params double[] differences)
            => Evaluate(spec, Context(100m, differences.SelectMany((d, lag) => new[]
            {
                (MacdLine.WithLag(lag).Name, 10 + d),
                (MacdSignal.WithLag(lag).Name, 10.0)
            }).ToArray()));

        Assert.That(At(0.5, -0.2, -0.3, -0.4).Status, Is.EqualTo(GateStatus.Open), "crossed at the last candle");
        Assert.That(At(0.5, 0.4, 0.3, -0.4).Status, Is.EqualTo(GateStatus.Open), "crossed 3 candles ago - still valid");
        Assert.That(At(0.5, 0.4, 0.3, 0.2).Status, Is.EqualTo(GateStatus.Blocked), "above all the time - no cross in the window");
        Assert.That(At(-0.1, 0.4, -0.3, -0.4).Status, Is.EqualTo(GateStatus.Blocked), "crossed, but back below");
        Assert.That(At(0.5, 0.0, -0.3, -0.4).Status, Is.EqualTo(GateStatus.Open), "from equal to above counts");
        Assert.That(Evaluate(spec, Context(100m, (MacdLine.Name, 1), (MacdSignal.Name, 0))).Reason, Does.EndWith("Indikator nicht verfügbar"), "earlier values missing");

        var rsiUp = new IndicatorCrossSpec(Rsi, Side.Above, null, 30m, 1);
        Assert.That(Evaluate(rsiUp, Context(100m, (Rsi.Name, 31), (Rsi.WithLag(1).Name, 29))).Status, Is.EqualTo(GateStatus.Open));
        Assert.That(Evaluate(rsiUp, Context(100m, (Rsi.Name, 32), (Rsi.WithLag(1).Name, 31))).Status, Is.EqualTo(GateStatus.Blocked));
        Assert.That(Evaluate(rsiUp with { Direction = Side.Below, Value = 70m }, Context(100m, (Rsi.Name, 69), (Rsi.WithLag(1).Name, 71))).Status, Is.EqualTo(GateStatus.Open));
    }

    [Test]
    public void Definitions_RoundTripThroughJson_WithAStableHash()
    {
        IndicatorGateSpec[] specs =
        [
            new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 35.50m),
            new PriceVsIndicatorSpec(Ema, Side.Below),
            new IndicatorCrossSpec(MacdLine, Side.Above, MacdSignal, null, 3),
            new IndicatorCrossSpec(Rsi, Side.Below, null, 70m, 1)
        ];
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with { EntryGates = specs.Select(s => s.ToDefinition()).ToList() };
        var json = DcaConfigSchema.ToCanonicalJson(config);

        Assert.That(json, Does.Contain("{\"kind\":\"IndicatorThreshold\",\"feature\":\"rsi(14)@1h\",\"operator\":\"lessThan\",\"value\":35.5}"));
        var back = DcaConfigSchema.Deserialize(json);
        Assert.That(DcaConfigSchema.ComputeHash(back), Is.EqualTo(DcaConfigSchema.ComputeHash(config)));
        Assert.That(back.EntryGates.Select(g => IndicatorGates.TryParse(g, out _)), Is.EqualTo(specs));

        // Another key order and number format for the same condition: same hash after reading.
        var handWritten = json.Replace("{\"kind\":\"IndicatorThreshold\",\"feature\":\"rsi(14)@1h\",\"operator\":\"lessThan\",\"value\":35.5}",
            "{\"value\":35.500,\"operator\":\"lessThan\",\"kind\":\"IndicatorThreshold\",\"feature\":\"rsi(14)@1h\"}");
        Assert.That(handWritten, Is.Not.EqualTo(json));
        Assert.That(DcaConfigSchema.ComputeHash(DcaConfigSchema.Deserialize(handWritten)), Is.EqualTo(DcaConfigSchema.ComputeHash(config)));

        // The file export/import of the panel carries them too.
        var (_, imported, _) = DcaConfigExport.Read(DcaConfigExport.Write("Mit Bedingungen", config, null, EngineHarness.T0));
        Assert.That(DcaConfigSchema.ComputeHash(imported), Is.EqualTo(DcaConfigSchema.ComputeHash(config)));

        // Configurations without conditions keep their hash (the list was always there, empty).
        var plain = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT");
        Assert.That(DcaConfigSchema.ComputeHash(DcaConfigSchema.Deserialize(DcaConfigSchema.ToCanonicalJson(plain))), Is.EqualTo(DcaConfigSchema.ComputeHash(plain)));
    }

    [Test]
    public void InvalidSettings_AreReported()
    {
        static IReadOnlyList<string> Errors(string kind, string settings)
        {
            var definition = new EntryGateDefinition
            {
                Kind = kind,
                Settings = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(settings)
            };
            IndicatorGates.TryParse(definition, out var errors);
            return errors;
        }

        Assert.That(Errors("IndicatorThreshold", """{"feature":"rsi(14)@1h","operator":"lessThan","value":35}"""), Is.Empty);
        Assert.That(Errors("IndicatorThreshold", """{"feature":"rsi(14)@2h","operator":"lessThan","value":35}"""), Has.One.Contains("kein Intervall"));
        Assert.That(Errors("IndicatorThreshold", """{"feature":"rsi(200)@1h","operator":"lessThan","value":35}"""), Has.One.Contains("außerhalb von 2 – 100"));
        Assert.That(Errors("IndicatorThreshold", """{"feature":"rsi(14)@1h","operator":"lessThan","value":135}"""), Has.One.Contains("zwischen 0 und 100"));
        Assert.That(Errors("IndicatorThreshold", """{"feature":"rsi(14)@1h[2]","operator":"lessThan","value":35}"""), Has.One.Contains("Versatz"));
        Assert.That(Errors("IndicatorThreshold", """{"feature":"rsi(14)@1h","operator":"near","value":35}"""), Has.One.Contains("Unbekannter Vergleich"));
        Assert.That(Errors("IndicatorThreshold", """{"feature":"rsi(14)@1h","operator":"lessThan","value":35,"extra":1}"""), Has.One.Contains("Unbekannte Einstellung"));
        Assert.That(Errors("PriceVsIndicator", """{"feature":"rsi(14)@1h","position":"below"}"""), Has.One.Contains("nur mit Kurs, EMA, DEMA oder VWAP"));
        Assert.That(Errors("IndicatorCross", """{"feature":"ema(9)@1h","direction":"above","other":"ema(21)@4h","validCandles":1}"""), Has.One.Contains("dasselbe Intervall"));
        Assert.That(Errors("IndicatorCross", """{"feature":"ema(9)@1h","direction":"above","other":"rsi(14)@1h","validCandles":1}"""), Has.One.Contains("Größenordnung"));
        Assert.That(Errors("IndicatorCross", """{"feature":"ema(9)@1h","direction":"above","validCandles":1}"""), Has.One.Contains("Entweder"));
        Assert.That(Errors("IndicatorCross", """{"feature":"ema(9)@1h","direction":"above","other":"ema(21)@1h","validCandles":0}"""), Has.One.Contains("zwischen 1 und 50"));
        Assert.That(Errors("Wellenanker", "{}"), Has.One.Contains("Unbekannter Gate-Typ"));
    }

    [Test]
    public void V01_AllowsConditions_OnlyWhereTheHostFeedsIndicators()
    {
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with
        {
            EntryGates = [new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 35m).ToDefinition()]
        };
        var app = DcaValidationContext.Default with { IndicatorsAvailable = true };

        IEnumerable<string> V01(DcaBotConfig c, DcaValidationContext context)
            => DcaConfigValidator.Evaluate(c, TestData.BtcPrice, TestData.BtcRules(), context).Issues.Where(i => i.Code == "V01").Select(i => i.Message);

        Assert.That(V01(config, app), Is.Empty);
        Assert.That(V01(config, DcaValidationContext.Default), Has.One.Contains("noch nicht unterstützt"), "the server (stage 2) until its runner feeds them");
        Assert.That(V01(config with { EntryGates = [new EntryGateDefinition { Kind = "MarketPhase" }] }, app), Has.One.Contains("Unbekannter Gate-Typ „MarketPhase“"));
        var broken = new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 135m).ToDefinition();
        Assert.That(V01(config with { EntryGates = [broken] }, app), Has.One.StartsWith("Einstiegsbedingung 1:"));
        var six = Enumerable.Range(0, 6).Select(i => new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 30m + i).ToDefinition()).ToList();
        Assert.That(V01(config with { EntryGates = six }, app), Has.One.StartsWith("Höchstens 5 Einstiegsbedingungen"));
        Assert.That(() => GateFactory.Create(config with { EntryGates = [broken] }), Throws.InstanceOf<NotSupportedException>());
    }

    [Test]
    public void Editor_AddsChangesAndRemovesConditions()
    {
        var editor = new DcaConfigEditor(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"), new DcaEditorMarket(TestData.BtcPrice, TestData.BtcRules()),
            validation: DcaValidationContext.Default with { IndicatorsAvailable = true });
        var rsi = new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 35m);

        Assert.That(editor.AddEntryCondition(rsi), Is.True);
        Assert.That(editor.AddEntryCondition(new PriceVsIndicatorSpec(Ema, Side.Below)), Is.True);
        editor.SetEntryCondition(0, rsi with { Value = 30m });
        Assert.That(editor.EntryConditions, Is.EqualTo(new IndicatorGateSpec[] { rsi with { Value = 30m }, new PriceVsIndicatorSpec(Ema, Side.Below) }));
        Assert.That(editor.Evaluation!.Issues.Where(i => i.Code == "V01"), Is.Empty);
        editor.RemoveEntryCondition(0);
        Assert.That(editor.EntryConditions.Single(), Is.EqualTo(new PriceVsIndicatorSpec(Ema, Side.Below)));

        for (var i = 0; i < 4; i++)
        {
            editor.AddEntryCondition(rsi with { Value = 20m + i });
        }

        Assert.That(editor.AddEntryCondition(rsi), Is.False, "five at most");
    }

    [Test]
    public void Engine_StartsTheCycle_OnlyOnceRsiIsBelow35()
    {
        var gate = new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 35m);
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with
        {
            Risk = new RiskSettings { PumpDump = new PumpDumpSettings { Enabled = false } },
            EntryGates = [gate.ToDefinition()]
        };
        var harness = new EngineHarness(config);

        void Close(double minute, double? rsi)
        {
            var time = EngineHarness.At(minute);
            var features = rsi is { } value ? new Dictionary<string, double> { [Rsi.Name] = value } : new Dictionary<string, double>();
            harness.Send(new CandleClosed(time, new Candle(time.AddMinutes(-1), 80_000m, 80_000m, 80_000m, 80_000m, 1m),
                new MarketContext(time, MarketPhase.Unknown, features)));
        }

        harness.Start(80_000m);
        Assert.That(harness.State.Cycle, Is.Null, "no indicator yet - no start");
        Assert.That(harness.All.OfType<Journal>().Last().Trace.Message, Is.EqualTo("Zyklusstart gesperrt: rsi(14)@1h < 35: Indikator nicht verfügbar"));

        Close(1, 52);
        Close(2, 41);
        Assert.That(harness.State.Cycle, Is.Null);
        // Journaled once per change of the blocking gates - not again for "nicht erfüllt" (same gate) or each candle.
        var blocked = harness.All.OfType<Journal>().Where(j => j.EventType == BotJournalEventType.GateBlocked).Select(j => j.Trace.Message).ToList();
        Assert.That(blocked, Is.EqualTo(new[] { "Zyklusstart gesperrt: rsi(14)@1h < 35: Indikator nicht verfügbar" }));
        Assert.That(harness.State.Gates.BlockingGates, Is.EqualTo("rsi(14)@1h < 35"));

        Close(3, 34.9);
        Assert.That(harness.State.Cycle, Is.Not.Null);
        Assert.That(harness.All.OfType<Journal>().Select(j => j.EventType), Does.Contain(BotJournalEventType.GateOpened));
        Assert.That(harness.Last.OfType<PlaceOrder>().Single().Ref.Role, Is.EqualTo(OrderRole.Base));
    }

    [Test]
    public void Backtest_CountsTheBlocksPerGate_TheSameWithMetricsOnly()
    {
        // RSI below 35 only from 06:00 to 08:00 of each day - the bot can start only then.
        var gate = new IndicatorThresholdSpec(Rsi, ComparisonOperator.LessThan, 35m);
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with
        {
            Risk = new RiskSettings { PumpDump = new PumpDumpSettings { Enabled = false } },
            EntryGates = [gate.ToDefinition()]
        };
        var candles = BacktestData.Synthetic(3);
        var provider = new FunctionProvider(t => t.Hour is >= 6 and < 8 ? 30 : 50);

        var full = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), new BacktestSettings { FundingMode = FundingMode.Off }, provider);
        var lean = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), new BacktestSettings { FundingMode = FundingMode.Off }, provider,
            options: new BacktestRunOptions { MetricsOnly = true });

        var stat = full.Metrics.GateBlocks!.Single();
        Assert.That(stat.Gate, Is.EqualTo("rsi(14)@1h < 35"));
        Assert.That(stat.Episodes, Is.GreaterThanOrEqualTo(3));
        Assert.That(stat.BlockedTime, Is.GreaterThan(TimeSpan.FromHours(6)).And.LessThan(TimeSpan.FromDays(3)));
        Assert.That(full.Cycles.All(c => c.StartedAt.Hour is >= 6 and < 8), Is.True, "every cycle started while RSI < 35");
        Assert.That(BacktestResultSerializer.SerializeMetrics(lean.Metrics), Is.EqualTo(BacktestResultSerializer.SerializeMetrics(full.Metrics)));

        var free = BacktestRunner.Run(config with { EntryGates = [] }, candles, null, TestData.BtcRules(), new BacktestSettings { FundingMode = FundingMode.Off });
        Assert.That(free.Metrics.GateBlocks, Is.Null);
        Assert.That(free.Metrics.Cycles, Is.GreaterThan(full.Metrics.Cycles));
        Assert.That(BacktestResultSerializer.SerializeMetrics(free.Metrics), Does.Not.Contain("gateBlocks"), "metrics without blocks look as before");
    }

    /// <summary>RSI by close time, known from the close on.</summary>
    private sealed class FunctionProvider(Func<DateTime, double> rsi) : IMarketContextProvider
    {
        public MarketContext GetContext(DateTime closeTime)
            => new(closeTime, MarketPhase.Unknown, new Dictionary<string, double> { [Rsi.Name] = rsi(closeTime) });

        public string Identity => "test";
    }
}
