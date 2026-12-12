using System.Globalization;
using System.Text.Json.Serialization;

namespace CryptoManager.Net.Bots.Core;

/// <summary>
/// What the engine wants done (ARCHITEKTUR §6.1) - its ONLY output besides the new state. The engine never talks to
/// an exchange: the backtest's simulated venue or the live exchange adapter executes these and reports the outcome
/// back as <see cref="BotEvent"/>s. Closed hierarchy, serializable with a "$type" discriminator.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(EnsureMarketSetup), nameof(EnsureMarketSetup))]
[JsonDerivedType(typeof(PlaceOrder), nameof(PlaceOrder))]
[JsonDerivedType(typeof(CancelOrder), nameof(CancelOrder))]
[JsonDerivedType(typeof(SetPositionStop), nameof(SetPositionStop))]
[JsonDerivedType(typeof(ClearPositionStop), nameof(ClearPositionStop))]
[JsonDerivedType(typeof(ClosePosition), nameof(ClosePosition))]
[JsonDerivedType(typeof(ScheduleTimer), nameof(ScheduleTimer))]
[JsonDerivedType(typeof(Journal), nameof(Journal))]
[JsonDerivedType(typeof(StatusChanged), nameof(StatusChanged))]
[JsonDerivedType(typeof(CycleClosed), nameof(CycleClosed))]
public abstract record BotCommand;

/// <summary>Set leverage and check/set margin and position mode for the symbol before trading.</summary>
public sealed record EnsureMarketSetup(decimal Leverage, MarginMode MarginMode, bool OneWay) : BotCommand;

/// <param name="Price">Limit price; null for market orders.</param>
public sealed record PlaceOrder(OrderRef Ref, OrderSide Side, OrderKind Kind, decimal? Price, decimal Quantity, bool ReduceOnly) : BotCommand;

public sealed record CancelOrder(OrderRef Ref) : BotCommand;

/// <summary>Native position-level take profit / stop loss at the exchange (market execution when triggered).
/// Setting it again replaces the previous trigger price.</summary>
public sealed record SetPositionStop(PositionStopKind Kind, decimal TriggerPrice) : BotCommand;

public sealed record ClearPositionStop(PositionStopKind Kind) : BotCommand;

/// <summary>Reduce-only market order for the whole position.</summary>
public sealed record ClosePosition(OrderRef Ref, OrderSide Side, decimal Quantity, CloseReason Reason) : BotCommand;

/// <summary>Informational: the engine will act at <paramref name="At"/> (it also checks due timers on every event,
/// so a driver may ignore this or answer with <see cref="TimerElapsed"/>).</summary>
public sealed record ScheduleTimer(DateTime At, string Tag) : BotCommand;

public enum JournalLevel
{
    Debug,
    Info,
    Warning,
    Error
}

public enum BotJournalEventType
{
    BotStarted,
    BotPaused,
    BotResumed,
    BotStopping,
    BotStopped,
    BotError,
    CycleStarted,
    CycleClosed,
    GateBlocked,
    GateOpened,
    BaseOrderRepriced,
    BaseOrderRetry,
    BaseOrderFilled,
    AveragingOrderFilled,
    AveragingOrderSkipped,
    TakeProfitUpdated,
    StopLossUpdated,
    TrailingTakeProfitArmed,
    CloseRequested,
    TargetReached,
    ConfigChanged,
    ConfigApplied,
    ConfigChangeRejected,
    OrderRejected,
    PositionChangedExternally,
    UnexpectedEvent,

    /// <summary>I3: averaging orders held back by the averaging condition (withdrawn, not placed, or a level reached
    /// while held back).</summary>
    AveragingOrderHeldBack,

    /// <summary>I3: the averaging condition holds again - orders placed again / bought at market.</summary>
    AveragingOrderReleased,

    /// <summary>DCA-17: an impulse near the TP took the limit TP off the book, or it ended before the TP (back on the book).</summary>
    ImpulseWatching,

    /// <summary>DCA-17: the price reached the TP during an impulse - the ride with the floor stop began.</summary>
    ImpulseRideStarted,

    /// <summary>DCA-17: the ride ended (pullback, fade, floor, max. duration) - the position is closed.</summary>
    ImpulseRideEnded,

    /// <summary>DCA-18: after a profit the bot waits for the pullback - or the price ran away without one, or the time
    /// limit passed while it keeps waiting.</summary>
    ReentryWaiting,

    /// <summary>DCA-18: the pullback was reached - the bot waits for the reversal.</summary>
    ReentryArmed,

    /// <summary>DCA-18: reversal (or time limit with a normal start, or block switched off) - the next cycle may start.</summary>
    ReentryReleased,

    /// <summary>DCA-22: the break-even was reached - the stop moved to break-even or behind a level, the MOs are cancelled.</summary>
    BreakEvenSet,

    /// <summary>DCA-24: a breakout through a level (waiting for its retest) or the retest that frees the start.</summary>
    LevelRetest
}

/// <summary>Why the engine did (or didn't do) something: a German message plus structured, invariant-formatted data
/// (sorted keys, so the same decision always serializes identically). Stage 3 analyses build on these.</summary>
public sealed record DecisionTrace(string Message, IReadOnlyDictionary<string, string> Data)
{
    public static DecisionTrace Of(string message, params (string Key, object? Value)[] data)
    {
        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in data)
        {
            sorted[key] = value switch
            {
                null => "",
                decimal number => DecimalText.Format(number),
                IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString() ?? ""
            };
        }

        return new DecisionTrace(message, sorted);
    }
}

public sealed record Journal(JournalLevel Level, BotJournalEventType EventType, DecisionTrace Trace) : BotCommand;

public sealed record StatusChanged(BotStatus Status, BotStopReason? Reason, string Message) : BotCommand;

/// <summary>
/// A cycle ended - structured result for backtest metrics (stage 1) and the server's cycle table (stage 2). Not in
/// the original §6.1 list: parsing journal texts for this would be fragile.
/// </summary>
public sealed record CycleClosed(CycleSummary Summary) : BotCommand;

/// <param name="AverageEntryPrice">Average price of ALL entry fills of the cycle.</param>
/// <param name="RealizedGross">PnL of the exits before fees and funding.</param>
/// <param name="NetPnl">RealizedGross − Fees + Funding.</param>
/// <param name="PositionLeftOpen">True when the bot stopped with <see cref="StopMode.KeepPosition"/> - the position
/// still exists at the exchange and its result is not part of <paramref name="NetPnl"/>.</param>
public sealed record CycleSummary(
    int Number,
    DateTime StartedAt,
    DateTime ClosedAt,
    CloseReason Reason,
    decimal AnchorPrice,
    decimal AverageEntryPrice,
    decimal MaxPositionQuantity,
    int AveragingOrdersFilled,
    decimal RealizedGross,
    decimal Fees,
    decimal Funding,
    decimal NetPnl,
    bool PositionLeftOpen)
{
    /// <summary>I3: averaging levels the averaging condition held back at least once in this cycle.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AveragingHeldBack { get; init; }

    /// <summary>I3: levels the price reached while held back and that were not filled by the cycle's end.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AveragingMissed { get; init; }

    /// <summary>DCA-17: what ended the cycle's impulse ride; null without one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImpulseExit? ImpulseExit { get; init; }

    /// <summary>DCA-17: net result of the ride minus what the regular TP would have made (same quantity at the TP price
    /// with its fee) - the "Mehrgewinn", negative when the ride gave back more than it won; null without a ride.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? ImpulseExtraPnl { get; init; }

    /// <summary>DCA-21: the level family of the take profit at the close; null with the percentage TP.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Features.LevelFamily? TakeProfitLevel { get; init; }

    /// <summary>DCA-21: reward/risk of the level TP when the position opened; null with the percentage TP.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? StartRr { get; init; }

    /// <summary>DCA-22: the level family of the stop loss before the break-even; null with the percentage stop.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Features.LevelFamily? StopLossLevel { get; init; }

    /// <summary>DCA-22: the break-even was reached in this cycle.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BreakEven { get; init; }

    /// <summary>DCA-23: the coverage of the ladder that ended at the stop's level; null with the configured ladder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? LadderCoveragePct { get; init; }

    /// <summary>DCA-24: the level family whose retest started the cycle; null otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Features.LevelFamily? RetestLevel { get; init; }
}
