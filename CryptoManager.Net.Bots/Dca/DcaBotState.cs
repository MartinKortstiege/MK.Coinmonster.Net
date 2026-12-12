using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Gates;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Dca;

public enum CyclePhase
{
    /// <summary>The base order is placed but not (completely) filled yet.</summary>
    BaseOrderPending,

    /// <summary>Position open: averaging orders, take profit and stop loss are managed.</summary>
    InPosition,

    /// <summary>A market close was requested (trailing TP, target, stop) and its fill is awaited.</summary>
    Closing
}

public enum BotOrderStatus
{
    /// <summary>Sent, not acknowledged yet (a backtest venue may never send an acknowledgement - treated as active).</summary>
    PendingNew,
    Open,
    PartiallyFilled,
    Filled,
    CancelRequested,
    Canceled,
    Rejected
}

public enum LadderLevelStatus
{
    /// <summary>Not placed yet (waiting for a free slot under "Limit aktiver Orders").</summary>
    Pending,
    Placed,
    Filled,

    /// <summary>Never placed or cancelled for good: outside min/max price, behind the (trailing) stop loss, or rejected.</summary>
    Skipped
}

/// <summary>
/// The complete, serializable state of one DCA bot - everything <see cref="DcaEngine"/> needs to continue, so a
/// snapshot after any event lets a restarted server resume exactly there (story DCA-3 AK7). Immutable: the engine
/// returns a new instance and never mutates the input. Collections are ordered lists (no hash-ordered dictionaries)
/// so the serialized form is deterministic.
/// </summary>
public sealed record DcaBotState
{
    /// <summary>Opaque id (server: the DcaBot id; backtest: any label). Only used by drivers, e.g. for ClientOrderIds.</summary>
    public required string BotId { get; init; }

    /// <summary>The configuration in effect. Ladder fields of a running cycle never change mid-cycle - see
    /// <see cref="PendingConfig"/>.</summary>
    public required DcaBotConfig Config { get; init; }

    /// <summary>A configuration with ladder changes, applied at the next cycle start (decision E6).</summary>
    public DcaBotConfig? PendingConfig { get; init; }

    public required SymbolTradingRules Rules { get; init; }

    public BotStatus Status { get; init; } = BotStatus.Draft;

    public BotStopReason? StopReason { get; init; }

    public string? StatusMessage { get; init; }

    public decimal? LastPrice { get; init; }

    /// <summary>Time of the last handled event.</summary>
    public DateTime? Now { get; init; }

    /// <summary>Earliest start of the next cycle (cycle cooldown).</summary>
    public DateTime? NextCycleAllowedAt { get; init; }

    public int LastCycleNumber { get; init; }

    public DcaTotals Totals { get; init; } = new();

    public GateState Gates { get; init; } = new();

    /// <summary>Rolling window of closed 1m candles for the gates (as long as the longest gate window needs).</summary>
    public ImmutableList<CloseSample> RecentCloses { get; init; } = [];

    /// <summary>Market context of the latest closed candle (stage 3; always null in stage 1).</summary>
    public MarketContext? LastMarketContext { get; init; }

    /// <summary>The running cycle; null while waiting for the next start.</summary>
    public DcaCycleState? Cycle { get; init; }

    /// <summary>DCA-18: after a profit the next start waits for pullback and reversal; null otherwise (never set without
    /// the block).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReentryWatch? Reentry { get; init; }

    /// <summary>DCA-18: what the reentry waits came to so far; null until the first one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReentryTotals? ReentryTotals { get; init; }

    /// <summary>DCA-24: breakouts waiting for their retest and the last close's signal; null without the block.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LevelRetestState? LevelRetest { get; init; }

    /// <summary>The bot runs its configuration as it acts (<see cref="DcaDynamics.Effective"/>) - switched-off blocks
    /// never reach the engine, in the backtest as live.</summary>
    public static DcaBotState Create(string botId, DcaBotConfig config, SymbolTradingRules rules)
        => new() { BotId = botId, Config = DcaDynamics.Effective(config), Rules = rules };
}

/// <summary>Results of all CLOSED cycles.</summary>
public sealed record DcaTotals
{
    public int CyclesClosed { get; init; }

    /// <summary>Cycles closed with a positive net result.</summary>
    public int CyclesWon { get; init; }

    /// <summary>Net result of all closed cycles (gross − fees + funding) - Bitsgap's "Bot-Profit".</summary>
    public decimal RealizedPnl { get; init; }

    public decimal Fees { get; init; }

    public decimal Funding { get; init; }
}

public sealed record GateState
{
    /// <summary>The latest cooldown any gate demanded (e.g. pump/dump) - no start before this time.</summary>
    public DateTime? BlockedUntil { get; init; }

    /// <summary>The gate that demanded <see cref="BlockedUntil"/>.</summary>
    public string? BlockedUntilGate { get; init; }

    /// <summary>Names of the gates that blocked at the last journaled evaluation, comma separated; null = open. Only
    /// updated while the bot waits for a cycle start - the engine journals when this changes, not on every tick.</summary>
    public string? BlockingGates { get; init; }
}

public sealed record LadderLevel(int Index, decimal Price, decimal Quantity)
{
    public LadderLevelStatus Status { get; init; } = LadderLevelStatus.Pending;

    /// <summary>I3: the averaging condition held this level back at least once (withdrawn, not placed, or reached).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HeldBack { get; init; }

    /// <summary>I3: the price reached the level while it was held back - missed unless it fills later in the cycle.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReachedWhileHeldBack { get; init; }
}

/// <summary>One order of the cycle with its CUMULATIVE fill state (see <see cref="OrderFilled"/>).</summary>
public sealed record BotOrderState(OrderRef Ref, OrderSide Side, OrderKind Kind, decimal? Price, decimal Quantity, bool ReduceOnly)
{
    public BotOrderStatus Status { get; init; } = BotOrderStatus.PendingNew;

    public decimal FilledQuantity { get; init; }

    public decimal AverageFillPrice { get; init; }

    public decimal Fee { get; init; }

    public string? ExchangeOrderId { get; init; }

    /// <summary>Still able to fill (pending, open, partially filled or cancel requested).</summary>
    [JsonIgnore]
    public bool IsActive => Status is BotOrderStatus.PendingNew or BotOrderStatus.Open or BotOrderStatus.PartiallyFilled or BotOrderStatus.CancelRequested;

    /// <summary>Active and not on its way out.</summary>
    [JsonIgnore]
    public bool IsWorking => Status is BotOrderStatus.PendingNew or BotOrderStatus.Open or BotOrderStatus.PartiallyFilled;
}

public sealed record DcaCycleState
{
    public required int Number { get; init; }

    public required CyclePhase Phase { get; init; }

    public required DateTime StartedAt { get; init; }

    /// <summary>Reinvest factor (Marge + Bot-Profit) / Marge applied to all order margins of this cycle; 1 without reinvest.</summary>
    public decimal MarginScale { get; init; } = 1;

    /// <summary>Planned base quantity (sum over all base order revisions).</summary>
    public decimal BaseTargetQuantity { get; init; }

    /// <summary>P₀ - average fill price of the base order, set when the base order completes.</summary>
    public decimal? AnchorPrice { get; init; }

    /// <summary>A_max - average if all planned averaging orders filled (stop-loss reference, ARCHITEKTUR §5.4).</summary>
    public decimal? MaxWeightedAveragePrice { get; init; }

    public ImmutableList<LadderLevel> Ladder { get; init; } = [];

    public ImmutableList<BotOrderState> Orders { get; init; } = [];

    public decimal PositionQuantity { get; init; }

    /// <summary>Cost basis of the open position: quantity × average price.</summary>
    public decimal PositionNotional { get; init; }

    [JsonIgnore]
    public decimal AveragePrice => PositionQuantity > 0 ? PositionNotional / PositionQuantity : 0;

    public decimal MaxPositionQuantity { get; init; }

    /// <summary>All entry fills of the cycle (for the summary's average entry price).</summary>
    public decimal EntryQuantity { get; init; }

    public decimal EntryNotional { get; init; }

    public int AveragingOrdersFilled { get; init; }

    public decimal RealizedGross { get; init; }

    public decimal Fees { get; init; }

    public decimal Funding { get; init; }

    /// <summary>Current take-profit target (regular) or activation price (trailing).</summary>
    public decimal? TakeProfitPrice { get; init; }

    /// <summary>The market take profit currently set as native position stop at the exchange, if any.</summary>
    public decimal? PositionTakeProfitStop { get; init; }

    /// <summary>The stop loss currently set as native position stop at the exchange, if any.</summary>
    public decimal? StopLossPrice { get; init; }

    public bool TrailingTakeProfitArmed { get; init; }

    public decimal? TrailingTakeProfitExtreme { get; init; }

    /// <summary>Best price since the anchor - drives the trailing stop loss.</summary>
    public decimal? TrailingStopExtreme { get; init; }

    public DateTime? BaseTimeoutAt { get; init; }

    public int BaseReprices { get; init; }

    public int BaseRejects { get; init; }

    /// <summary>Base order cancelled on timeout; the re-priced order is placed once the cancel is confirmed.</summary>
    public bool BaseRepricePending { get; init; }

    /// <summary>Base order rejected; retried on the next closed candle.</summary>
    public bool BaseRetryPending { get; init; }

    public int TakeProfitRetries { get; init; }

    public bool TakeProfitRetryPending { get; init; }

    public int CloseRetries { get; init; }

    public bool CloseRetryPending { get; init; }

    /// <summary>Why the requested market close happens (phase <see cref="CyclePhase.Closing"/>).</summary>
    public CloseReason? PendingCloseReason { get; init; }

    /// <summary>Stop the bot with this reason once the closing fill arrived.</summary>
    public BotStopReason? StopAfterClose { get; init; }

    /// <summary>I3, place-while-true: the averaging condition failed at the last candle close - the orders are
    /// withdrawn until it holds again (journaled on each change).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AveragingWithheld { get; init; }

    /// <summary>DCA-17: where the take profit stands with impulse trailing (never anything but Resting without it).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TakeProfitPhase TakeProfitPhase { get; init; }

    /// <summary>DCA-17: an impulse runs, as of the last candle close (with hysteresis: it ends below the fade threshold).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ImpulseActive { get; init; }

    /// <summary>DCA-17: the running ride; null before one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImpulseRide? Ride { get; init; }

    /// <summary>DCA-17: what ended the ride - set with the close.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImpulseExit? RideExit { get; init; }

    /// <summary>DCA-21: the level the take profit sits at; null with the percentage TP.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LevelTarget? TakeProfitLevel { get; init; }

    /// <summary>DCA-21: the level and RR chosen when the position opened; null when it opened with the percentage TP.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LevelTarget? StartLevel { get; init; }

    /// <summary>DCA-22: the level the stop loss sits behind before the break-even; null with the percentage stop.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LevelStop? StopLossLevel { get; init; }

    /// <summary>DCA-22: the break-even price, set when it was reached; null before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? BreakEvenPrice { get; init; }

    /// <summary>DCA-22: after the break-even, the level the stop was moved behind; null = at the break-even.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LevelStop? TrailLevel { get; init; }

    /// <summary>DCA-23: the coverage of the cycle's ladder when it ends at the stop's level; null with the configured ladder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? LadderCoveragePct { get; init; }

    /// <summary>DCA-24: the level family whose retest started the cycle; null otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Features.LevelFamily? RetestLevel { get; init; }
}

/// <summary>The take profit with impulse trailing (DCA-17, ARCHITEKTUR §9.7 B).</summary>
public enum TakeProfitPhase
{
    /// <summary>As always: limit TP on the book (or the market TP as position stop).</summary>
    Resting,

    /// <summary>An impulse in the approach zone: the TP is off the book, only virtual.</summary>
    Watching,

    /// <summary>The TP was reached during the impulse: the bot follows the price, the floor stop protects.</summary>
    Riding
}

/// <summary>The start of an impulse ride - the floor, and what the regular TP would have made ("Mehrgewinn").</summary>
public sealed record ImpulseRide(DateTime StartedAt, decimal TakeProfitPrice, decimal FloorPrice, decimal Quantity, decimal AveragePrice,
    decimal RealizedGrossBefore, decimal FeesBefore);

/// <summary>A sub-state of "waiting for start" (DCA-18, ARCHITEKTUR §9.7 C): the bot closed with a profit at
/// <see cref="ExitPrice"/> and waits for the pullback, then - <see cref="Armed"/> - for the reversal from
/// <see cref="Extreme"/>.</summary>
/// <param name="Since">The close of the cycle - the wait (and its time limit) counts from here.</param>
public sealed record ReentryWatch(decimal ExitPrice, DateTime Since)
{
    /// <summary>The pullback was reached; from now on the reversal counts.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Armed { get; init; }

    /// <summary>Since the pullback the price furthest against the trade (Long: the low) - the reversal's reference.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? Extreme { get; init; }

    /// <summary>Before any pullback the price ran on by the pullback's size beyond the exit price ("verpasste Bewegung").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MissedMove { get; init; }

    /// <summary>The time limit passed while the bot keeps waiting (journaled once).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TimeLimitPassed { get; init; }
}

/// <summary>DCA-18: the waits so far - finished ones by how they ended, plus the moves missed while waiting.</summary>
public sealed record ReentryTotals
{
    /// <summary>Starts after pullback and reversal ("Wiedereinstiege").</summary>
    public int Reentries { get; init; }

    /// <summary>Starts after the time limit (<see cref="ReentryTimeout.Start"/>).</summary>
    public int TimeLimitStarts { get; init; }

    /// <summary>Waits in which the price ran away before any pullback.</summary>
    public int MissedMoves { get; init; }

    /// <summary>From the profit close to the release, summed over the finished waits.</summary>
    public TimeSpan TotalWait { get; init; }
}

/// <summary>Snapshot (de)serialization of <see cref="DcaBotState"/> - same canonical conventions as the config schema
/// (camelCase, enums as strings, normalized decimals), so equal states serialize to equal JSON.</summary>
public static class DcaBotStateSerializer
{
    public static JsonSerializerOptions Options => DcaConfigSchema.SerializerOptions;

    public static string Serialize(DcaBotState state) => JsonSerializer.Serialize(state, Options);

    public static DcaBotState Deserialize(string json)
        => JsonSerializer.Deserialize<DcaBotState>(json, Options) ?? throw new JsonException("Empty bot state.");

    public static string Serialize(IReadOnlyList<BotCommand> commands) => JsonSerializer.Serialize(commands, Options);

    public static string Serialize(BotEvent evt) => JsonSerializer.Serialize(evt, Options);
}
