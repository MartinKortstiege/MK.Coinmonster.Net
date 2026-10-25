using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Backtesting;

/// <summary>Average entry and take profit of one cycle between two of its fills (or the last fill and the close).</summary>
public sealed record CycleLevel(int Cycle, DateTime From, DateTime To, decimal AveragePrice, decimal TakeProfitPrice);

/// <summary>
/// The levels the chart draws for a backtest (story DCA-6 AK 2: "je Zyklus zeitlich begrenzte Segmente für
/// Durchschnittspreis und TP"). Both move with every averaging fill, so a cycle gets one level per entry fill, each
/// lasting until the next fill or the end of the cycle. Computed from the fills with the planner's own price rules -
/// the same TP the engine placed.
/// </summary>
public static class BacktestCycleLevels
{
    /// <param name="config">The configuration the run was made with (direction and take-profit rules).</param>
    public static IReadOnlyList<CycleLevel> Compute(BacktestResult result, DcaBotConfig config)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(config);

        var tickSize = result.Info.Rules.TickSize;
        var tpPct = DcaPriceRules.TakeProfitPct(config.TakeProfit);
        var closedAt = result.Cycles.ToDictionary(c => c.Number, c => c.ClosedAt);
        var levels = new List<CycleLevel>();

        foreach (var cycle in result.Fills
                     .Where(f => f.OrderRef is { IsEntry: true })
                     .GroupBy(f => f.OrderRef!.Value.Cycle)
                     .OrderBy(g => g.Key))
        {
            var entries = cycle.OrderBy(f => f.Time).ToList();
            var anchor = entries[0].Price;
            // A cycle still open at the end of the data has no summary - its levels run to the end of the run.
            var end = closedAt.TryGetValue(cycle.Key, out var closed) ? closed : result.Info.To;

            decimal quantity = 0;
            decimal notional = 0;
            for (var i = 0; i < entries.Count; i++)
            {
                quantity += entries[i].Quantity;
                notional += entries[i].Quantity * entries[i].Price;
                var average = notional / quantity;
                var reference = DcaPriceRules.TakeProfitReference(config.TakeProfit, average, anchor);
                var takeProfit = DcaPriceRules.TakeProfitPrice(config.Direction, reference, tpPct, tickSize);
                var to = i + 1 < entries.Count ? entries[i + 1].Time : end;
                levels.Add(new CycleLevel(cycle.Key, entries[i].Time, to, average, takeProfit));
            }
        }

        return levels;
    }
}
