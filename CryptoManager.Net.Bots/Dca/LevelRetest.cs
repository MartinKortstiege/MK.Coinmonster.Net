using System.Collections.Immutable;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>DCA-24: a level the close broke through, waiting for its retest.</summary>
public sealed record LevelRetestWatch(LevelFamily Family, string LevelName, DateTime BrokenAt)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Text => LevelModel.DisplayName(Family);
}

/// <summary>DCA-24: the retest confirmed at this candle close - the start is free until the next close.</summary>
public sealed record LevelRetestSignal(LevelFamily Family, string LevelName, decimal LevelPrice, DateTime At)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Text => LevelModel.DisplayName(Family);
}

/// <summary>DCA-24: the breakouts waiting for their retest and the signal of the last candle close.</summary>
public sealed record LevelRetestState
{
    public ImmutableList<LevelRetestWatch> Breakouts { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LevelRetestSignal? Signal { get; init; }
}

/// <summary>
/// "Einstieg nach Level-Retest" (DCA-24, ARCHITEKTUR §9.8 E), pure, at every 1m candle close. Long:
/// <code>
/// Breakout: previous close ≤ L and close > L (impulsive: the close rose ≥ impulse % within W minutes)
/// Retest:   a later candle within N candles: low ≤ L · (1 + z) and close > L  → signal
/// Failed:   a close under L · (1 − z) before that, or N candles passed        → the breakout is forgotten
/// </code>
/// Short mirrored (high, from above). L is the level's value at the candle close.
/// </summary>
public static class LevelRetest
{
    /// <param name="previousClose">The close of the candle before; null at the very start (no breakout then).</param>
    /// <param name="impulseMovePct">The move in the trade's direction over <see cref="LevelRetestSettings.ImpulseWindowMinutes"/>
    /// up to this close, in %; only used with <see cref="LevelRetestSettings.ImpulsePct"/> (null there = not impulsive).</param>
    /// <returns>The next state and the breakouts this candle started.</returns>
    public static (LevelRetestState State, IReadOnlyList<LevelRetestWatch> Breakouts) Next(LevelRetestSettings settings, TradeDirection direction,
        LevelRetestState state, DateTime time, Candle candle, decimal? previousClose, decimal? impulseMovePct, MarketContext? context)
    {
        var dir = direction.Sign();
        var z = settings.TolerancePct / 100;
        var watches = state.Breakouts.Where(w => time - w.BrokenAt <= TimeSpan.FromMinutes(settings.ValidCandles)).ToList();
        var started = new List<LevelRetestWatch>();
        LevelRetestSignal? signal = null;
        IReadOnlyList<Level> levels = context == null ? [] : LevelModel.From(context, settings.Families, settings.SwingPct);
        foreach (var level in levels)
        {
            var price = (decimal)level.Price;
            var watch = watches.FirstOrDefault(w => w.LevelName == level.Name);
            if (watch != null)
            {
                var touched = dir > 0 ? candle.Low <= price * (1 + z) : candle.High >= price * (1 - z);
                if (dir * (candle.Close - price) > 0 && touched)
                {
                    signal ??= new LevelRetestSignal(level.Family, level.Name, price, time);
                    watches.Remove(watch);
                }
                else if (dir * (candle.Close - price * (1 - dir * z)) < 0)
                {
                    watches.Remove(watch);
                }

                continue;
            }

            if (previousClose is { } previous && dir * (previous - price) <= 0 && dir * (candle.Close - price) > 0 && Impulsive(settings, impulseMovePct))
            {
                var broken = new LevelRetestWatch(level.Family, level.Name, time);
                watches.Add(broken);
                started.Add(broken);
            }
        }

        return (new LevelRetestState { Breakouts = [.. watches], Signal = signal }, started);
    }

    private static bool Impulsive(LevelRetestSettings settings, decimal? move)
        => settings.ImpulsePct is not { } impulse || move >= impulse;
}
