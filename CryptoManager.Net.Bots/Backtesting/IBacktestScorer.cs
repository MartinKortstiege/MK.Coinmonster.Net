namespace CryptoManager.Net.Bots.Backtesting;

/// <summary>
/// Turns a run's metrics into ONE comparable number (higher = better) - for sorting backtests in stage 1 and as the
/// exchangeable objective of the stage-3 optimizer (ARCHITEKTUR §9.1). The version is stored with every score.
/// </summary>
public interface IBacktestScorer
{
    string Version { get; }

    decimal Score(BacktestMetrics metrics);
}

/// <summary>
/// Return on margin, punished by drawdown:
/// <code>
/// liquidated        → −1000 (always last)
/// ROI ≥ 0           → ROI% · (1 − DD)
/// ROI &lt; 0           → ROI% · (1 + DD)          (DD = max. drawdown as fraction 0..1)
/// </code>
/// More return is always better, more drawdown always worse - also for losing runs (a plain ROI·(1 − DD) would make
/// a deep drawdown look BETTER on a loss).
/// </summary>
public sealed class DefaultBacktestScorer : IBacktestScorer
{
    public const string ScorerVersion = "1.0";

    public const decimal LiquidationScore = -1000m;

    public static DefaultBacktestScorer Instance { get; } = new();

    public string Version => ScorerVersion;

    public decimal Score(BacktestMetrics metrics)
    {
        if (metrics.Liquidated)
        {
            return LiquidationScore;
        }

        var drawdown = Math.Min(1m, metrics.MaxDrawdownPct / 100m);
        return metrics.NetProfitPct >= 0
            ? metrics.NetProfitPct * (1 - drawdown)
            : metrics.NetProfitPct * (1 + drawdown);
    }
}
