namespace CryptoManager.Net.Bots.Backtesting;

/// <summary>
/// How a backtest runs - not what it simulates: the options never change a metric (only whether lists are kept and
/// whether a hopeless run ends early), so they are not part of the <see cref="BacktestRunKey"/>. Made for the stage-3
/// optimizer (PLAN_Bot-Optimierer.md §7: thousands of runs on one series); normal backtests use <see cref="Full"/>.
/// </summary>
public sealed record BacktestRunOptions
{
    public static BacktestRunOptions Full { get; } = new();

    /// <summary>No fill, cycle and equity lists - the metrics are bit-identical to a full run.</summary>
    public bool MetricsOnly { get; init; }

    /// <summary>Ends the run (after the current candle) once the maximum drawdown exceeds this percentage -
    /// <see cref="BacktestEndReason.DrawdownLimit"/>; the metrics then cover the run up to there.</summary>
    public decimal? MaxDrawdownPct { get; init; }

    /// <summary>Ends the run (after the current candle) at a liquidation even when the engine would go on -
    /// <see cref="BacktestEndReason.Liquidated"/>. The DCA engine stops itself anyway (<see cref="BacktestEndReason.BotStopped"/>).</summary>
    public bool StopAtLiquidation { get; init; }
}
