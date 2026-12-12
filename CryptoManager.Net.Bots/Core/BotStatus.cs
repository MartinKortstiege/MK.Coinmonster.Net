namespace CryptoManager.Net.Bots.Core;

/// <summary>ARCHITEKTUR §6.2: Draft → Running ⇄ Paused → Stopping → Stopped(Reason), plus Error.</summary>
public enum BotStatus
{
    Draft,
    Running,

    /// <summary>No NEW cycles; a running cycle keeps being managed (TP, averaging orders, SL).</summary>
    Paused,

    /// <summary>The position is being closed before the bot stops.</summary>
    Stopping,
    Stopped,

    /// <summary>The engine cannot continue normally (e.g. base order rejected repeatedly). No new entries; TP/SL of an
    /// open position stay in place.</summary>
    Error
}

public enum BotStopReason
{
    BotStop,
    StopLoss,
    ProfitTarget,
    MaxLoss,
    Liquidation,
    Error
}

public enum CloseReason
{
    TakeProfit,
    TrailingTakeProfit,
    StopLoss,
    TrailingStopLoss,
    ProfitTarget,
    MaxLoss,
    Liquidation,
    BotStop,

    /// <summary>The position was closed outside the bot (manual intervention or an unexplained change).</summary>
    External,

    /// <summary>DCA-17: the impulse ride at the take profit ended - a profit exit, also via the floor stop (never a stop
    /// loss, decided 2026-10-28: "Nach Stop Loss: Bot stoppen" doesn't apply). Which trigger: <see cref="ImpulseExit"/>.</summary>
    ImpulseTrailing
}

/// <summary>What ended an impulse ride (DCA-17).</summary>
public enum ImpulseExit
{
    /// <summary>The price fell back by the deviation from its best since the TP.</summary>
    Pullback,

    /// <summary>The impulse faded at a candle close.</summary>
    Fade,

    /// <summary>The floor stop at the exchange was hit.</summary>
    Floor,

    /// <summary>The maximum ride duration passed.</summary>
    MaxDuration
}

public enum StopMode
{
    /// <summary>Cancel everything and close the position at market.</summary>
    ClosePosition,

    /// <summary>Cancel averaging and take-profit orders but leave the position - and its native stop loss - open.</summary>
    KeepPosition
}

public enum PositionStopKind
{
    TakeProfit,
    StopLoss
}

/// <summary>Why the position changed without one of the bot's own order fills explaining it.</summary>
public enum ExternalChangeReason
{
    /// <summary>The native (exchange-side) stop loss was triggered.</summary>
    StopLoss,

    /// <summary>The native take-profit position stop (market TP) was triggered.</summary>
    TakeProfit,
    Liquidation,
    Manual,
    Unknown
}
