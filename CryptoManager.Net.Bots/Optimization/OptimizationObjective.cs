using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Optimization;

/// <summary>What "better" means (PLAN_Bot-Optimierer.md §4).</summary>
public enum OptimizationGoal
{
    /// <summary>The backtest scorer (default: return × (1 − drawdown)) - the same number the backtest list sorts by.</summary>
    Balanced,

    /// <summary>Net profit; the drawdown only as a limit (<see cref="OptimizationLimits.MaxDrawdownPct"/>).</summary>
    MaxProfit,

    /// <summary>The smallest drawdown among candidates reaching <see cref="OptimizationLimits.MinNetProfitPct"/>.</summary>
    MinDrawdown
}

/// <summary>Hard limits - a candidate beyond any of them is excluded, not just scored lower.</summary>
public sealed record OptimizationLimits
{
    public decimal? MaxDrawdownPct { get; init; }

    /// <summary>The closest the (mark) price may come to the estimated liquidation, in %.</summary>
    public decimal? MinLiquidationDistancePct { get; init; }

    /// <summary>Few cycles are luck (PLAN §4) - scaled down for the shortened stages of the search.</summary>
    public int MinCycles { get; init; } = 10;

    /// <summary>Only for <see cref="OptimizationGoal.MinDrawdown"/>.</summary>
    public decimal MinNetProfitPct { get; init; }
}

/// <summary>Score of one evaluation (higher = better), or why it is out.</summary>
public readonly record struct CandidateScore(decimal? Score, string? ExclusionReason)
{
    public static CandidateScore Excluded(string reason) => new(null, reason);
}

/// <summary>
/// Turns a candidate's backtest into its score: liquidation and the hard <see cref="OptimizationLimits"/> exclude it,
/// the <see cref="OptimizationGoal"/> gives the number, and validator warnings that point at a real risk cost
/// <see cref="WarningPenalty"/> of the score's magnitude each (PLAN §4: warnings are a penalty, errors are never run).
/// </summary>
/// <remarks>Penalized: V04 (cross liquidation close to the ladder), V05 (orders behind the stop loss), V07 (take profit
/// below the fees), V08 (martingale). Not V03 (leverage) and V06 (price range) - the user fixed those for every
/// candidate alike.</remarks>
public sealed class OptimizationObjective
{
    public const decimal WarningPenalty = 0.05m;

    private static readonly HashSet<string> PenalizedWarnings = ["V04", "V05", "V07", "V08"];
    private readonly IBacktestScorer _scorer;

    public OptimizationObjective(OptimizationGoal goal = OptimizationGoal.Balanced, OptimizationLimits? limits = null, IBacktestScorer? scorer = null)
    {
        Goal = goal;
        Limits = limits ?? new OptimizationLimits();
        _scorer = scorer ?? DefaultBacktestScorer.Instance;
    }

    public OptimizationGoal Goal { get; }

    public OptimizationLimits Limits { get; }

    /// <summary>Stored with every job - scores of different versions are not comparable.</summary>
    public string Version => $"{Goal}/{_scorer.Version}/w{WarningPenalty}";

    /// <param name="part">Share of the period the metrics cover (the minimum cycle count scales with it).</param>
    public CandidateScore Score(BacktestMetrics metrics, IReadOnlyList<ValidationIssue> issues, PeriodPart part)
    {
        if (metrics.Liquidated)
        {
            return CandidateScore.Excluded("liquidiert");
        }

        if (Limits.MaxDrawdownPct is { } maxDrawdown && metrics.MaxDrawdownPct > maxDrawdown)
        {
            return CandidateScore.Excluded($"Drawdown über {maxDrawdown} %");
        }

        if (Limits.MinLiquidationDistancePct is { } minDistance && metrics.MinLiquidationDistancePct is { } distance && distance < minDistance)
        {
            return CandidateScore.Excluded($"Liquidationsabstand unter {minDistance} %");
        }

        var minCycles = part.Scale(Limits.MinCycles);
        if (metrics.Cycles < minCycles)
        {
            return CandidateScore.Excluded($"weniger als {minCycles} Zyklen");
        }

        decimal raw;
        switch (Goal)
        {
            case OptimizationGoal.MaxProfit:
                raw = metrics.NetProfitPct;
                break;
            case OptimizationGoal.MinDrawdown:
                if (metrics.NetProfitPct < Limits.MinNetProfitPct)
                {
                    return CandidateScore.Excluded($"Rendite unter {Limits.MinNetProfitPct} %");
                }

                raw = -metrics.MaxDrawdownPct;
                break;
            default:
                raw = _scorer.Score(metrics);
                break;
        }

        var warnings = issues.Count(i => i.Severity == ValidationSeverity.Warning && PenalizedWarnings.Contains(i.Code));
        return new CandidateScore(raw - Math.Abs(raw) * WarningPenalty * warnings, null);
    }
}

/// <summary>The first <see cref="Numerator"/>/<see cref="Denominator"/> of the optimization period - the shortened
/// stages of successive halving (PLAN §5). Integer arithmetic, so a third of 43 200 candles is exactly 14 400.</summary>
public readonly record struct PeriodPart(int Numerator, int Denominator)
{
    public static PeriodPart Whole { get; } = new(1, 1);

    public bool IsWhole => Numerator == Denominator;

    public decimal Fraction => (decimal)Numerator / Denominator;

    /// <summary>The part of <paramref name="total"/>, rounded up (at least 1 of a positive total).</summary>
    public int Scale(int total) => (total * Numerator + Denominator - 1) / Denominator;

    /// <summary>This part of a period's candles - the first <see cref="Scale"/> of them, no copy.</summary>
    public CandleSeries Of(CandleSeries candles) => IsWhole ? candles : candles.Slice(0, Scale(candles.Count));

    /// <summary>[From, To) of this part of the candles; null without candles.</summary>
    public (DateTime From, DateTime To)? RangeOf(CandleSeries candles)
    {
        var part = Of(candles);
        return part.Count == 0 ? null : (part.FirstOpenTime!.Value, part.LastOpenTime!.Value + part.Interval);
    }

    /// <summary>The candles opening before <paramref name="end"/> - mark prices cut at a part's end.</summary>
    public static CandleSeries Until(CandleSeries candles, DateTime end)
    {
        var index = candles.IndexOf(end);
        return candles.Slice(0, index >= 0 ? index : ~index);
    }

    public static IReadOnlyList<FundingPoint>? FundingUntil(IReadOnlyList<FundingPoint>? funding, DateTime end) => funding?.Where(f => f.Time < end).ToList();

    public override string ToString() => IsWhole ? "1" : $"{Numerator}/{Denominator}";
}
