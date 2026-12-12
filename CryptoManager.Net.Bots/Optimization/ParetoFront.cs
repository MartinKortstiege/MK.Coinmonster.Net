namespace CryptoManager.Net.Bots.Optimization;

/// <summary>
/// The candidates no other candidate beats in BOTH profit and drawdown (PLAN §4: the user picks the compromise
/// himself) - higher profit and lower drawdown are better.
/// </summary>
public static class ParetoFront
{
    /// <summary>Non-dominated items, ascending by drawdown (then descending by profit). Equal points are all kept.</summary>
    public static IReadOnlyList<T> Of<T>(IEnumerable<T> items, Func<T, decimal> profit, Func<T, decimal> drawdown)
    {
        var points = items.Select(item => (Item: item, Profit: profit(item), Drawdown: drawdown(item))).ToList();
        return points
            .Where(p => !points.Any(q => q.Profit >= p.Profit && q.Drawdown <= p.Drawdown && (q.Profit > p.Profit || q.Drawdown < p.Drawdown)))
            .OrderBy(p => p.Drawdown)
            .ThenByDescending(p => p.Profit)
            .Select(p => p.Item)
            .ToList();
    }
}
