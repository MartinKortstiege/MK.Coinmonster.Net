using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>A take profit at a level (DCA-21): the level (family, feature, price) and the TP before it with its RR.</summary>
public sealed record LevelTarget(LevelFamily Family, string LevelName, decimal LevelPrice, decimal Price, decimal Rr)
{
    /// <summary>"Wochen-VWAP, RR 2,3" - journal and chart label.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Text => $"{LevelModel.DisplayName(Family)}, RR {Rr.ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("de-CH"))}";
}

/// <summary>
/// The take profit at a level (DCA-21, ARCHITEKTUR §9.8 B), pure: which level, and how far the TP may move per step.
/// Long shown, Short mirrored.
/// </summary>
public static class LevelTakeProfit
{
    /// <summary>The nearest level zone beyond the price whose TP (edge minus buffer) lies between
    /// <see cref="LevelTakeProfitSettings.MinPct"/> and <see cref="LevelTakeProfitSettings.MaxPct"/> beyond the average
    /// and reaches RR = (TP − A) / (A − SL) ≥ <see cref="LevelTakeProfitSettings.RrMin"/>; null when none does (or
    /// without context or risk).</summary>
    public static LevelTarget? Select(LevelTakeProfitSettings settings, TradeDirection direction, MarketContext? context, decimal average,
        decimal stopLoss, decimal price, decimal tickSize)
    {
        var dir = direction.Sign();
        var risk = dir * (average - stopLoss);
        if (context == null || risk <= 0 || average <= 0)
        {
            return null;
        }

        var zones = LevelModel.Cluster(LevelModel.From(context, settings.Families, settings.SwingPct), (double)settings.ClusterPct);
        var ordered = dir > 0 ? zones : zones.Reverse();
        var rounding = dir > 0 ? PriceRounding.Down : PriceRounding.Up;
        foreach (var zone in ordered)
        {
            var level = dir > 0 ? zone.Levels[0] : zone.Levels[^1];
            var levelPrice = (decimal)level.Price;
            if (dir * (levelPrice - average) > average * settings.MaxPct / 100)
            {
                break;
            }

            var tp = DecimalRounding.RoundPrice(levelPrice * (1 - dir * settings.BufferPct / 100), tickSize, rounding);
            if (dir * (tp - price) <= 0 || dir * (tp - average) < average * settings.MinPct / 100)
            {
                continue;
            }

            var rr = dir * (tp - average) / risk;
            if (rr >= settings.RrMin)
            {
                return new LevelTarget(level.Family, level.Name, levelPrice, tp, Math.Round(rr, 2, MidpointRounding.AwayFromZero));
            }
        }

        return null;
    }

    /// <summary>(TP − A) / (A − SL), rounded to 2 places; 0 without risk.</summary>
    public static decimal Rr(TradeDirection direction, decimal takeProfit, decimal average, decimal stopLoss)
    {
        var dir = direction.Sign();
        var risk = dir * (average - stopLoss);
        return risk > 0 ? Math.Round(dir * (takeProfit - average) / risk, 2, MidpointRounding.AwayFromZero) : 0;
    }

    /// <summary>
    /// Where a TP at <paramref name="current"/> moves towards <paramref name="target"/> (§9.8 B): not at all once the
    /// price is within <see cref="LevelTakeProfitSettings.FreezePct"/> of it or the move is below
    /// <see cref="LevelTakeProfitSettings.MinMovePct"/>; away from the price by at most
    /// <see cref="LevelTakeProfitSettings.MaxStepPct"/> per step (a level jumping at 00:00 UTC is not chased).
    /// </summary>
    public static decimal Throttle(LevelTakeProfitSettings settings, TradeDirection direction, decimal current, decimal target, decimal price,
        decimal tickSize)
    {
        var dir = direction.Sign();
        if (current == target || current <= 0)
        {
            return current;
        }

        var gap = dir * (current - price);
        if (gap >= 0 && gap <= current * settings.FreezePct / 100)
        {
            return current;
        }

        var next = target;
        var maxStep = current * settings.MaxStepPct / 100;
        if (dir * (target - current) > maxStep)
        {
            next = DecimalRounding.RoundPrice(current + dir * maxStep, tickSize, dir > 0 ? PriceRounding.Down : PriceRounding.Up);
        }

        return Math.Abs(next - current) < current * settings.MinMovePct / 100 ? current : next;
    }
}
