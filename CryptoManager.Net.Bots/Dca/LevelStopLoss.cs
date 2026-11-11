using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>A stop loss at a level (DCA-22): the level (family, feature, price) and the stop behind it.</summary>
public sealed record LevelStop(LevelFamily Family, string LevelName, decimal LevelPrice, decimal Price)
{
    /// <summary>"Wochen-VWAP" - journal and chart label.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Text => LevelModel.DisplayName(Family);
}

/// <summary>DCA-23: a cycle's ladder ending just before the stop's level, the stop behind it and the ladder's coverage.</summary>
public sealed record LadderFit(DcaPlan Plan, LevelStop Stop, decimal CoveragePct);

/// <summary>
/// The stop loss at a level, the ladder to it and the break-even (DCA-22/23, ARCHITEKTUR §9.8 C/D), pure. Long shown, Short mirrored; every
/// stop is rounded towards the entry like <see cref="DcaPriceRules.StopLossPrice"/>.
/// </summary>
public static class LevelStopLoss
{
    /// <summary>Before the break-even: the nearest level zone behind <paramref name="behind"/> (Long: under the ladder's last
    /// order), the stop <see cref="LevelStopLossSettings.BufferPct"/> behind its edge, at most
    /// <see cref="LevelStopLossSettings.MaxPct"/> from the max. weighted average and before <paramref name="liquidation"/>;
    /// null when none.</summary>
    public static LevelStop? Select(LevelStopLossSettings settings, TradeDirection direction, MarketContext? context, decimal behind,
        decimal maxWeightedAverage, decimal? liquidation, decimal tickSize)
    {
        var dir = direction.Sign();
        foreach (var level in Candidates(settings, direction, context))
        {
            var levelPrice = (decimal)level.Price;
            if (dir * (levelPrice - behind) >= 0)
            {
                continue;
            }

            var stop = DcaPriceRules.StopLossPrice(direction, levelPrice, settings.BufferPct, tickSize);
            if (dir * (maxWeightedAverage - stop) > maxWeightedAverage * settings.MaxPct / 100
                || (liquidation is { } liq && dir * (stop - liq) <= 0))
            {
                break;
            }

            return new LevelStop(level.Family, level.Name, levelPrice, stop);
        }

        return null;
    }

    /// <summary>
    /// "Leiter bis zum Level" (DCA-23, §9.8 C): the nearest level zone behind <paramref name="price"/> at least
    /// <see cref="LevelStopLossSettings.LadderMinPct"/> away takes the ladder - its last order <see cref="LevelStopLossSettings.BufferPct"/>
    /// before the zone's edge, the step after §5.2, the stop the buffer behind the edge. Null when no such ladder keeps the stop
    /// within <see cref="LevelStopLossSettings.MaxPct"/> of its max. weighted average and before its liquidation;
    /// <paramref name="levelInReach"/> then tells whether there was a level within <see cref="LevelStopLossSettings.MaxPct"/> at all.
    /// </summary>
    public static LadderFit? FitLadder(LevelStopLossSettings settings, DcaBotConfig config, MarketContext? context, decimal price, SymbolTradingRules rules,
        out bool levelInReach, decimal? crossAccountEquity = null)
    {
        levelInReach = false;
        var direction = config.Direction;
        var dir = direction.Sign();
        var averaging = config.Averaging;
        if (averaging.Count <= 0 || price <= 0)
        {
            return null;
        }

        foreach (var level in Candidates(settings, direction, context))
        {
            var levelPrice = (decimal)level.Price;
            if (dir * (price - levelPrice) <= 0)
            {
                continue;
            }

            var stop = DcaPriceRules.StopLossPrice(direction, levelPrice, settings.BufferPct, rules.TickSize);
            levelInReach |= dir * (price - stop) <= price * settings.MaxPct / 100;
            var coverage = dir * (price - levelPrice * (1 + dir * settings.BufferPct / 100)) / price * 100;
            if (coverage < settings.LadderMinPct)
            {
                continue;
            }

            DcaPlan plan;
            try
            {
                var step = DcaLadder.StepForCoverage(coverage, averaging.StepMultiplier, averaging.Count);
                plan = DcaPlanner.Plan(config with { Averaging = averaging with { StepPct = step } }, price, rules, crossAccountEquity);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }

            // Further levels only lie further away - the stop would be even larger.
            if (dir * (plan.MaxWeightedAveragePrice - stop) > plan.MaxWeightedAveragePrice * settings.MaxPct / 100
                || (plan.LastOrder.LiquidationPrice is { } liquidation && dir * (stop - liquidation) <= 0))
            {
                return null;
            }

            return new LadderFit(plan, new LevelStop(level.Family, level.Name, levelPrice, stop), coverage);
        }

        return null;
    }

    /// <summary>The price reached A + triggerRr · (A − SL) (Long) - and there is a risk at all.</summary>
    public static bool BreakEvenReached(BreakEvenSettings breakEven, TradeDirection direction, decimal average, decimal stopLoss, decimal price)
    {
        var dir = direction.Sign();
        var risk = dir * (average - stopLoss);
        return risk > 0 && dir * (price - average) >= breakEven.TriggerRr * risk;
    }

    /// <summary>Break-even: the average plus the entry fees paid (<paramref name="entryFeeFraction"/> of the position's value),
    /// the exit fee of a stop and the buffer - a stop exit there ends at or above zero. Rounded towards the profit.</summary>
    public static decimal BreakEvenPrice(BreakEvenSettings breakEven, TradeDirection direction, decimal average, decimal entryFeeFraction,
        decimal exitFeeRate, decimal tickSize)
        => DecimalRounding.RoundPrice(average * (1 + direction.Sign() * (entryFeeFraction + exitFeeRate + breakEven.BufferPct / 100)), tickSize,
            direction == TradeDirection.Long ? PriceRounding.Up : PriceRounding.Down);

    /// <summary>After the break-even (§9.8 D): the highest usable level between <paramref name="breakEven"/> and the price
    /// (Long) - its stop at or beyond the break-even and at least <see cref="BreakEvenSettings.MinGapPct"/> from the price;
    /// null when none (the stop stays at the break-even).</summary>
    public static LevelStop? Trail(LevelStopLossSettings settings, TradeDirection direction, MarketContext? context, decimal breakEven, decimal price,
        decimal tickSize)
    {
        var dir = direction.Sign();
        var limit = price * (1 - dir * settings.BreakEven.MinGapPct / 100);
        foreach (var level in Candidates(settings, direction, context))
        {
            var levelPrice = (decimal)level.Price;
            var stop = DcaPriceRules.StopLossPrice(direction, levelPrice, settings.BufferPct, tickSize);
            if (dir * (limit - stop) < 0)
            {
                continue;
            }

            return dir * (stop - breakEven) >= 0 ? new LevelStop(level.Family, level.Name, levelPrice, stop) : null;
        }

        return null;
    }

    /// <summary>The zones' edges facing the price from above (Long: each zone's highest level), the highest first.</summary>
    private static IEnumerable<Level> Candidates(LevelStopLossSettings settings, TradeDirection direction, MarketContext? context)
    {
        if (context == null)
        {
            return [];
        }

        var zones = LevelModel.Cluster(LevelModel.From(context, settings.Families, settings.SwingPct), (double)settings.ClusterPct);
        return direction == TradeDirection.Long ? zones.Reverse().Select(z => z.Levels[^1]) : zones.Select(z => z.Levels[0]);
    }
}
