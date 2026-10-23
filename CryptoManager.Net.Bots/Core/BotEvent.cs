using System.Text.Json.Serialization;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Core;

/// <summary>
/// Everything that can happen to a bot (ARCHITEKTUR §6.1) - the engine's ONLY input. Every event carries its own
/// <see cref="Time"/>; the engine never reads a clock, so the same event list always produces the same result
/// (backtest = replay = live). Closed hierarchy, serializable with a "$type" discriminator (stage 2 persists them).
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(BotStarted), nameof(BotStarted))]
[JsonDerivedType(typeof(CandleClosed), nameof(CandleClosed))]
[JsonDerivedType(typeof(PriceObserved), nameof(PriceObserved))]
[JsonDerivedType(typeof(OrderAccepted), nameof(OrderAccepted))]
[JsonDerivedType(typeof(OrderFilled), nameof(OrderFilled))]
[JsonDerivedType(typeof(OrderCanceled), nameof(OrderCanceled))]
[JsonDerivedType(typeof(OrderRejected), nameof(OrderRejected))]
[JsonDerivedType(typeof(PositionChangedExternally), nameof(PositionChangedExternally))]
[JsonDerivedType(typeof(FundingApplied), nameof(FundingApplied))]
[JsonDerivedType(typeof(TimerElapsed), nameof(TimerElapsed))]
[JsonDerivedType(typeof(PauseRequested), nameof(PauseRequested))]
[JsonDerivedType(typeof(ResumeRequested), nameof(ResumeRequested))]
[JsonDerivedType(typeof(StopRequested), nameof(StopRequested))]
[JsonDerivedType(typeof(ConfigChangeRequested), nameof(ConfigChangeRequested))]
public abstract record BotEvent(DateTime Time);

/// <summary>Starts a <see cref="BotStatus.Draft"/> bot. Config, rules and bot id are part of the initial state
/// (<see cref="DcaBotState.Create"/>), the event only brings the current price.</summary>
public sealed record BotStarted(DateTime Time, decimal ReferencePrice) : BotEvent(Time);

/// <param name="Time">The candle's CLOSE time.</param>
/// <param name="MarketContext">Stage 3: what is known about the market at the close (null in stage 1).</param>
public sealed record CandleClosed(DateTime Time, Candle Candle, MarketContext? MarketContext = null) : BotEvent(Time);

public sealed record PriceObserved(DateTime Time, decimal Price) : BotEvent(Time);

public sealed record OrderAccepted(DateTime Time, OrderRef Ref, string? ExchangeOrderId) : BotEvent(Time);

/// <summary>
/// CUMULATIVE fill state of one order (quantity, average price and fee over ALL fills so far) - receiving the same
/// state twice, or an older one after a newer one, changes nothing. That makes fill handling idempotent across
/// WebSocket duplicates, polling and restart reconciliation.
/// </summary>
public sealed record OrderFilled(DateTime Time, OrderRef Ref, decimal CumulativeQuantity, decimal AveragePrice, decimal CumulativeFee, bool IsMaker)
    : BotEvent(Time);

public sealed record OrderCanceled(DateTime Time, OrderRef Ref) : BotEvent(Time);

public sealed record OrderRejected(DateTime Time, OrderRef Ref, string Reason) : BotEvent(Time);

/// <summary>
/// The position changed without one of the bot's own order fills explaining it: the native stop loss or market take
/// profit triggered, the position was liquidated, or someone intervened manually.
/// </summary>
/// <param name="Quantity">Remaining position quantity AFTER the change (0 = closed).</param>
/// <param name="AveragePrice">Remaining position's average price, if known.</param>
/// <param name="ExitPrice">Execution price of the closed part, if known (otherwise the last price is assumed).</param>
/// <param name="Fee">Fee of the closing execution, if known.</param>
public sealed record PositionChangedExternally(DateTime Time, decimal Quantity, decimal? AveragePrice, ExternalChangeReason Reason,
    decimal? ExitPrice = null, decimal? Fee = null) : BotEvent(Time);

/// <param name="Amount">Signed: positive = received, negative = paid.</param>
public sealed record FundingApplied(DateTime Time, decimal Amount) : BotEvent(Time);

/// <summary>Optional exact wake-up for a timer the engine scheduled (<see cref="ScheduleTimer"/>). Not required:
/// the engine also processes due timers on every other event.</summary>
public sealed record TimerElapsed(DateTime Time, string Tag) : BotEvent(Time);

public sealed record PauseRequested(DateTime Time) : BotEvent(Time);

public sealed record ResumeRequested(DateTime Time) : BotEvent(Time);

public sealed record StopRequested(DateTime Time, StopMode Mode) : BotEvent(Time);

/// <summary>Applied by field class (decision E6): risk fields immediately, ladder fields from the next cycle,
/// identity fields never.</summary>
public sealed record ConfigChangeRequested(DateTime Time, DcaBotConfig NewConfig) : BotEvent(Time);
