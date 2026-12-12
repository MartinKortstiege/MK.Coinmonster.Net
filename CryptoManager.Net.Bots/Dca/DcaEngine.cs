using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>
/// The DCA bot's decision logic (ARCHITEKTUR §6, story DCA-3): a pure, deterministic state machine shared by the
/// backtester and the live server runner (decision E1). Stateless and thread-safe; <see cref="Handle"/> never mutates
/// its input and never reads a clock - all time comes from the events.
/// </summary>
/// <remarks>
/// <para><b>Bot status:</b> Draft → (BotStarted) Running ⇄ (Pause/Resume) Paused → Stopping (position being closed)
/// → Stopped(reason). Error = no new entries, an open position keeps its TP/SL.</para>
/// <para><b>Cycle:</b> waiting (no cycle) → [gates open, cooldown over] BaseOrderPending → [base filled, or timeout
/// with a partial fill ≥ min qty] InPosition → [TP limit / market TP / native SL / liquidation fill] closed, or
/// [trailing TP, profit target, max loss, stop] Closing → [close fill] closed → waiting again (or stopped).</para>
/// <para><b>Rules</b> (§6.3): 1 cycle start, 2 base timeout/re-price, 3 base filled → ladder + TP + SL,
/// 4 averaging fill → move TP (and SL with average reference), refill the active slots, 5 take profit,
/// 6 stop loss + after-hit action, 7 profit target / max loss, 8 liquidation, 9 stop (close/keep position),
/// 10 config change by field class, 11 rejections.</para>
/// </remarks>
public sealed class DcaEngine : IBotEngine<DcaBotState>
{
    /// <summary>Raise on EVERY behavior change of the engine (stored with backtest runs and live bots).</summary>
    /// <remarks>1.1.0 (I2): entry conditions on indicator features; blocking gates are joined with " | " (feature
    /// names contain commas). 1.2.0 (I3): optional averaging condition - averaging orders held back / withdrawn and
    /// placed again, or bought at market once a level is reached. 1.3.0 (DCA-17): impulse trailing at the take profit -
    /// TP off the book during an impulse near it, the ride from the TP with a floor stop, exits by pullback, fade, floor,
    /// max. duration (<see cref="CloseReason.ImpulseTrailing"/>). 1.4.0 (DCA-18): reentry after a pullback - after a
    /// profit the next start waits for pullback and reversal (<see cref="DcaBotState.Reentry"/>). 1.5.0 (DCA-21): take
    /// profit at a level with the RR start check (gate "RR zu klein"). 1.6.0 (DCA-22): stop loss at a level (gate "Kein
    /// SL-Level") and break-even with the stop following levels.</remarks>
    public const string EngineVersion = "1.8.0";

    /// <summary>Separator of several blocking gate names in the gate state and the journal's "gates" field.</summary>
    public const string GateSeparator = " | ";

    public string Version => EngineVersion;

    public (DcaBotState State, IReadOnlyList<BotCommand> Commands) Handle(DcaBotState state, BotEvent evt)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(evt);

        var step = new DcaEngineStep(state, evt.Time);
        step.Handle(evt);
        return (step.State, step.Commands);
    }
}
