using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>
/// Feeds events into <see cref="DcaEngine"/> by hand (no simulator) and records everything, so every scenario test
/// can additionally verify S16 (same events → identical states/commands) and S17 (state serialized and restored
/// after ANY event behaves identically) with <see cref="VerifyDeterminismAndSnapshots"/>.
/// </summary>
internal sealed class EngineHarness
{
    public static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly DcaEngine _engine = new();
    private readonly List<BotEvent> _events = [];
    private readonly List<string> _stateBefore = [];
    private readonly List<string> _stateAfter = [];
    private readonly List<string> _commands = [];

    public EngineHarness(DcaBotConfig config, SymbolTradingRules? rules = null)
    {
        Initial = DcaBotState.Create("test", config, rules ?? TestData.BtcRules());
        State = Initial;
    }

    public DcaBotState Initial { get; }

    public DcaBotState State { get; private set; }

    public DcaCycleState Cycle => State.Cycle ?? throw new InvalidOperationException("No running cycle.");

    /// <summary>Commands of the last event.</summary>
    public IReadOnlyList<BotCommand> Last { get; private set; } = [];

    /// <summary>All commands so far.</summary>
    public List<BotCommand> All { get; } = [];

    public static DateTime At(double minutes) => T0.AddMinutes(minutes);

    public IReadOnlyList<BotCommand> Send(BotEvent evt)
    {
        var before = DcaBotStateSerializer.Serialize(State);
        var (state, commands) = _engine.Handle(State, evt);
        Assert.That(DcaBotStateSerializer.Serialize(State), Is.EqualTo(before), $"Handle must not mutate its input state ({evt.GetType().Name}).");

        _events.Add(evt);
        _stateBefore.Add(before);
        _stateAfter.Add(DcaBotStateSerializer.Serialize(state));
        _commands.Add(DcaBotStateSerializer.Serialize(commands));

        State = state;
        Last = commands;
        All.AddRange(commands);
        return commands;
    }

    public IReadOnlyList<BotCommand> Start(decimal price, double minute = 0) => Send(new BotStarted(At(minute), price));

    public IReadOnlyList<BotCommand> Price(decimal price, double minute) => Send(new PriceObserved(At(minute), price));

    public IReadOnlyList<BotCommand> Candle(double closeMinute, decimal close)
        => Send(new CandleClosed(At(closeMinute), new Candle(At(closeMinute - 1), close, close, close, close, 1m)));

    /// <summary>Cumulative fill with the fee the venue would charge (maker for limit fills, taker otherwise).</summary>
    public IReadOnlyList<BotCommand> Fill(string orderRef, decimal cumulativeQuantity, decimal price, double minute, bool maker = true)
    {
        var rate = maker ? State.Rules.MakerFeeRate : State.Rules.TakerFeeRate;
        return Send(new OrderFilled(At(minute), OrderRef.Parse(orderRef), cumulativeQuantity, price, cumulativeQuantity * price * rate, maker));
    }

    /// <summary>Fills the whole order at its own limit price (maker).</summary>
    public IReadOnlyList<BotCommand> FillAtLimit(string orderRef, double minute)
    {
        var order = Order(orderRef);
        return Fill(orderRef, order.Quantity, order.Price!.Value, minute);
    }

    public IReadOnlyList<BotCommand> Cancelled(string orderRef, double minute) => Send(new OrderCanceled(At(minute), OrderRef.Parse(orderRef)));

    public IReadOnlyList<BotCommand> Rejected(string orderRef, double minute) => Send(new OrderRejected(At(minute), OrderRef.Parse(orderRef), "test rejection"));

    public BotOrderState Order(string orderRef) => Cycle.Orders.Single(o => o.Ref == OrderRef.Parse(orderRef));

    /// <summary>Commands that act on the market or the bot status - journal entries and timer hints filtered out.</summary>
    public static List<BotCommand> Actions(IEnumerable<BotCommand> commands) => commands.Where(c => c is not Journal and not ScheduleTimer).ToList();

    public static List<Journal> Journals(IEnumerable<BotCommand> commands, BotJournalEventType type)
        => commands.OfType<Journal>().Where(j => j.EventType == type).ToList();

    public static PlaceOrder Limit(string orderRef, OrderSide side, decimal price, decimal quantity, bool reduceOnly = false)
        => new(OrderRef.Parse(orderRef), side, OrderKind.Limit, price, quantity, reduceOnly);

    public static CancelOrder Cancel(string orderRef) => new(OrderRef.Parse(orderRef));

    /// <summary>S16 + S17 for everything sent so far.</summary>
    public void VerifyDeterminismAndSnapshots()
    {
        // S16: replaying the same events from the same initial state gives identical states and commands.
        var state = Initial;
        for (var i = 0; i < _events.Count; i++)
        {
            var (next, commands) = new DcaEngine().Handle(state, _events[i]);
            Assert.That(DcaBotStateSerializer.Serialize(next), Is.EqualTo(_stateAfter[i]), $"S16: state differs after event {i}");
            Assert.That(DcaBotStateSerializer.Serialize(commands), Is.EqualTo(_commands[i]), $"S16: commands differ for event {i}");
            state = next;
        }

        // S17: a snapshot restored from JSON before ANY event continues exactly like the in-memory state.
        for (var i = 0; i < _events.Count; i++)
        {
            var restored = DcaBotStateSerializer.Deserialize(_stateBefore[i]);
            Assert.That(DcaBotStateSerializer.Serialize(restored), Is.EqualTo(_stateBefore[i]), $"S17: snapshot roundtrip changed the state before event {i}");

            var (next, commands) = _engine.Handle(restored, _events[i]);
            Assert.That(DcaBotStateSerializer.Serialize(next), Is.EqualTo(_stateAfter[i]), $"S17: restored state diverges after event {i}");
            Assert.That(DcaBotStateSerializer.Serialize(commands), Is.EqualTo(_commands[i]), $"S17: restored state emits different commands for event {i}");
        }
    }
}
