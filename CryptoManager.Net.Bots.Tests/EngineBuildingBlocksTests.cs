using System.Text.Json;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Gates;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Tests;

public class OrderRefTests
{
    [TestCase(1, OrderRole.Base, 0, 0, "1-B0r0")]
    [TestCase(3, OrderRole.Averaging, 2, 1, "3-M2r1")]
    [TestCase(12, OrderRole.TakeProfit, 0, 7, "12-T0r7")]
    [TestCase(4, OrderRole.Close, 0, 0, "4-C0r0")]
    public void Format_And_Parse_RoundTrip(int cycle, OrderRole role, int index, int revision, string text)
    {
        var orderRef = new OrderRef(cycle, role, index, revision);

        Assert.That(orderRef.ToString(), Is.EqualTo(text));
        Assert.That(OrderRef.Parse(text), Is.EqualTo(orderRef));
        Assert.That(orderRef.NextRevision().Revision, Is.EqualTo(revision + 1));
    }

    [TestCase("")]
    [TestCase("1-X0r0")]
    [TestCase("1-B0")]
    [TestCase("a-B0r0")]
    public void InvalidReferences_AreRejected(string text)
    {
        Assert.That(OrderRef.TryParse(text, out _), Is.False);
        Assert.Throws<FormatException>(() => OrderRef.Parse(text));
    }

    [Test]
    public void SerializesAsString()
        => Assert.That(JsonSerializer.Serialize(OrderRef.Parse("3-M2r1")), Is.EqualTo("\"3-M2r1\""));
}

public class GateTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static GateContext Context(decimal? lastPrice, params decimal[] closes)
        => new(T0.AddMinutes(closes.Length), lastPrice,
            closes.Select((close, i) => new CloseSample(T0.AddMinutes(i + 1), close)).ToList(), null);

    [Test]
    public void PumpDump_IsOpenWithoutEnoughHistory()
    {
        var gate = new PumpDumpGate(new PumpDumpSettings());
        Assert.That(gate.Evaluate(Context(80000m, 80000m, 70000m)).Status, Is.EqualTo(GateStatus.Open));
        Assert.That(gate.RequiredHistoryMinutes, Is.EqualTo(16));
    }

    [Test]
    public void PumpDump_BlocksAMoveAtTheThreshold_AndAnchorsTheCooldownAtTheCandle()
    {
        var gate = new PumpDumpGate(new PumpDumpSettings { WindowMinutes = 15, ThresholdPct = 3m, CooldownMinutes = 30 });
        var closes = Enumerable.Repeat(80000m, 15).Append(82400m).ToArray(); // +3.0 % vs. 15 minutes earlier

        var decision = gate.Evaluate(Context(82400m, closes));

        Assert.That(decision.Status, Is.EqualTo(GateStatus.Blocked));
        Assert.That(decision.BlockedUntil, Is.EqualTo(T0.AddMinutes(16 + 30)));

        var calm = Enumerable.Repeat(80000m, 15).Append(82300m).ToArray(); // +2.875 %
        Assert.That(gate.Evaluate(Context(82300m, calm)).Status, Is.EqualTo(GateStatus.Open));
    }

    [Test]
    public void PriceRange_BlocksOutsideTheRange()
    {
        var gate = new PriceRangeGate(76000m, 79000m);

        Assert.That(gate.Evaluate(Context(79000m)).Status, Is.EqualTo(GateStatus.Open), "bounds are inclusive");
        Assert.That(gate.Evaluate(Context(79000.1m)).Status, Is.EqualTo(GateStatus.Blocked));
        Assert.That(gate.Evaluate(Context(75999m)).Status, Is.EqualTo(GateStatus.Blocked));
        Assert.That(gate.Evaluate(Context(null)).Status, Is.EqualTo(GateStatus.Blocked), "no price, no start");
    }

    [Test]
    public void Factory_BuildsTheConfiguredGates_AndRejectsUnknownEntryGates()
    {
        var config = TestData.Tv1() with { Risk = TestData.Tv1().Risk with { MinPrice = 1m } };
        Assert.That(GateFactory.Create(config).Select(g => g.Name), Is.EqualTo(new[] { PumpDumpGate.GateName, PriceRangeGate.GateName }));

        var noGates = TestData.Tv1() with { Risk = TestData.Tv1().Risk with { PumpDump = new PumpDumpSettings { Enabled = false } } };
        Assert.That(GateFactory.Create(noGates), Is.Empty);

        var unknown = TestData.Tv1() with { EntryGates = [new EntryGateDefinition { Kind = "MarketPhase" }] };
        Assert.Throws<NotSupportedException>(() => GateFactory.Create(unknown));
    }

    [Test]
    public void NullMarketContextProvider_KnowsNothing()
        => Assert.That(NullMarketContextProvider.Instance.GetContext(T0), Is.Null);
}

public class EngineSerializationTests
{
    [Test]
    public void EventsAndCommands_RoundTripPolymorphically()
    {
        var at = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        BotEvent[] events =
        [
            new BotStarted(at, 80000m),
            new CandleClosed(at, new Candle(at.AddMinutes(-1), 1m, 2m, 0.5m, 1.5m, 10m), MarketContext.Unknown(at)),
            new OrderFilled(at, OrderRef.Parse("1-M2r0"), 0.002m, 78800m, 0.03152m, true),
            new PositionChangedExternally(at, 0m, null, ExternalChangeReason.StopLoss, 73799.8m, 0.5m),
            new ConfigChangeRequested(at, TestData.Tv1())
        ];

        foreach (var evt in events)
        {
            var json = DcaBotStateSerializer.Serialize(evt);
            var back = JsonSerializer.Deserialize<BotEvent>(json, DcaBotStateSerializer.Options);
            Assert.That(back!.GetType(), Is.EqualTo(evt.GetType()));
            Assert.That(DcaBotStateSerializer.Serialize(back), Is.EqualTo(json));
        }

        IReadOnlyList<BotCommand> commands =
        [
            new PlaceOrder(OrderRef.Parse("1-T0r1"), OrderSide.Sell, OrderKind.Limit, 80315.2m, 0.005m, true),
            new ClosePosition(OrderRef.Parse("1-C0r0"), OrderSide.Sell, 0.003m, CloseReason.ProfitTarget),
            new Journal(JournalLevel.Info, BotJournalEventType.CycleStarted, DecisionTrace.Of("x", ("b", 2m), ("a", "1")))
        ];
        var commandJson = DcaBotStateSerializer.Serialize(commands);
        Assert.That(commandJson, Does.Contain("\"$type\":\"PlaceOrder\"").And.Contain("\"ref\":\"1-T0r1\""));
        Assert.That(commandJson, Does.Contain("{\"a\":\"1\",\"b\":\"2\"}"), "decision data is sorted by key");
        var back2 = JsonSerializer.Deserialize<IReadOnlyList<BotCommand>>(commandJson, DcaBotStateSerializer.Options);
        Assert.That(DcaBotStateSerializer.Serialize(back2!), Is.EqualTo(commandJson));
    }

    [Test]
    public void EngineVersion_IsSet()
        => Assert.That(new DcaEngine().Version, Is.EqualTo(DcaEngine.EngineVersion).And.EqualTo("1.6.0"), "DCA-22: stop loss at a level and break-even");
}
