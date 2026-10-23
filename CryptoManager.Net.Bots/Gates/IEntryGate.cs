using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Gates;

public enum GateStatus
{
    Open,
    Blocked
}

/// <summary>One closed 1m candle as the gates see it: close time and close price.</summary>
public readonly record struct CloseSample(DateTime CloseTime, decimal Close);

/// <param name="Reason">German, stable text (no timestamps) - the engine journals a gate only when its decision
/// CHANGES, so the reason must not vary from tick to tick.</param>
/// <param name="BlockedUntil">Optional cooldown: the engine keeps the start blocked until then, even if a later
/// evaluation is open again.</param>
public sealed record GateDecision(string GateName, GateStatus Status, string Reason, DateTime? BlockedUntil = null)
{
    public static GateDecision Open(string gateName, string reason) => new(gateName, GateStatus.Open, reason);

    public static GateDecision Blocked(string gateName, string reason, DateTime? blockedUntil = null)
        => new(gateName, GateStatus.Blocked, reason, blockedUntil);
}

/// <param name="Time">Time of the event being handled.</param>
/// <param name="LastPrice">Last known price, null before the first price.</param>
/// <param name="RecentCloses">Closed 1m candles, oldest first, covering at least the gates' required history.</param>
/// <param name="MarketContext">Stage 3: market phase/features of the latest closed candle (null in stage 1).</param>
public sealed record GateContext(DateTime Time, decimal? LastPrice, IReadOnlyList<CloseSample> RecentCloses, MarketContext? MarketContext);

/// <summary>
/// A rule that allows or blocks the START of a new cycle (ARCHITEKTUR §5.7, decision E7). Stage 1: pump/dump
/// protection and the min/max price range; stage 3 adds market-phase / volume-strategy / AI gates through the same
/// interface, configured via <c>DcaBotConfig.EntryGates</c>. Implementations must be pure and deterministic.
/// </summary>
public interface IEntryGate
{
    string Name { get; }

    /// <summary>How many minutes of 1m closes the gate needs in <see cref="GateContext.RecentCloses"/>.</summary>
    int RequiredHistoryMinutes { get; }

    GateDecision Evaluate(GateContext context);
}
