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

/// <summary>
/// [<see cref="Start"/>/<see cref="Denominator"/>, <see cref="End"/>/<see cref="Denominator"/>) of the optimization
/// period: the shortened stages of successive halving (prefixes, PLAN §5) and, since O4, the walk-forward sections,
/// the test section and the staggered starts (<see cref="WalkForwardPlan"/>). Integer arithmetic, so a third of 43 200
/// candles is exactly 14 400, and two neighbouring parts share their boundary candle index - never a gap or an overlap.
/// Kept reduced (3/12 = 1/4), so equal parts are equal values.
/// </summary>
public readonly record struct PeriodPart
{
    /// <summary>The first <paramref name="numerator"/>/<paramref name="denominator"/> of the period.</summary>
    public PeriodPart(int numerator, int denominator) : this(0, numerator, denominator)
    {
    }

    private PeriodPart(int start, int end, int denominator)
    {
        if (denominator <= 0 || start < 0 || end <= start || end > denominator)
        {
            throw new ArgumentOutOfRangeException(nameof(denominator), $"[{start}, {end}) of {denominator} is not a part of a period.");
        }

        var divisor = Gcd(Gcd(start, end), denominator);
        Start = start / divisor;
        End = end / divisor;
        Denominator = denominator / divisor;
    }

    public static PeriodPart Whole { get; } = new(1, 1);

    /// <summary>[start/denominator, end/denominator) of the period.</summary>
    public static PeriodPart Range(int start, int end, int denominator) => new(start, end, denominator);

    public int Start { get; }

    public int End { get; }

    public int Denominator { get; }

    public bool IsWhole => Start == 0 && End == Denominator;

    /// <summary>Starts with the period (successive halving's parts, the walk-forward training).</summary>
    public bool IsPrefix => Start == 0;

    /// <summary>Its length as a share of the period.</summary>
    public decimal Fraction => (decimal)(End - Start) / Denominator;

    /// <summary>Its length's share of <paramref name="total"/>, rounded up (at least 1 of a positive total) - e.g. the
    /// minimum cycles on a third of the period.</summary>
    public int Scale(int total) => (int)(((long)total * (End - Start) + Denominator - 1) / Denominator);

    /// <summary>The first <paramref name="numerator"/>/<paramref name="denominator"/> of this part (a prefix of a
    /// prefix: successive halving on the walk-forward training).</summary>
    public PeriodPart PrefixOf(int numerator, int denominator)
    {
        if (!IsPrefix)
        {
            throw new InvalidOperationException($"{this} doesn't start with the period.");
        }

        return new PeriodPart(0, End * numerator, Denominator * denominator);
    }

    /// <summary>This part of a period's candles - no copy. The boundary index of a fraction is rounded up.</summary>
    public CandleSeries Of(CandleSeries candles)
    {
        if (IsWhole)
        {
            return candles;
        }

        var (from, to) = Indices(candles.Count);
        return candles.Slice(from, to - from);
    }

    /// <summary>[from, to) candle indices of this part in a series of <paramref name="count"/> candles.</summary>
    public (int From, int To) Indices(int count) => (Boundary(count, Start), Boundary(count, End));

    /// <summary>[From, To) of this part of the candles; null without candles.</summary>
    public (DateTime From, DateTime To)? RangeOf(CandleSeries candles)
    {
        var part = Of(candles);
        return part.Count == 0 ? null : (part.FirstOpenTime!.Value, part.LastOpenTime!.Value + part.Interval);
    }

    /// <summary>The candles opening in [<paramref name="from"/>, <paramref name="to"/>) - mark prices cut to a part.</summary>
    public static CandleSeries Between(CandleSeries candles, DateTime from, DateTime to)
    {
        var start = candles.IndexOf(from);
        var end = candles.IndexOf(to);
        start = start >= 0 ? start : ~start;
        end = end >= 0 ? end : ~end;
        return candles.Slice(start, Math.Max(0, end - start));
    }

    /// <summary>The funding settled in [<paramref name="from"/>, <paramref name="to"/>).</summary>
    public static IReadOnlyList<FundingPoint>? FundingBetween(IReadOnlyList<FundingPoint>? funding, DateTime from, DateTime to)
        => funding?.Where(f => f.Time >= from && f.Time < to).ToList();

    /// <summary>"1" (whole), "1/3" (a prefix - the form stored before O4) or "3-4/4" (the last quarter).</summary>
    public override string ToString() => IsWhole ? "1" : IsPrefix ? $"{End}/{Denominator}" : $"{Start}-{End}/{Denominator}";

    /// <summary>Reads <see cref="ToString"/>'s forms.</summary>
    public static PeriodPart Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text == "1")
        {
            return Whole;
        }

        var slash = text.IndexOf('/');
        var dash = text.IndexOf('-');
        var denominator = int.Parse(text[(slash + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        return dash < 0
            ? new PeriodPart(0, int.Parse(text[..slash], System.Globalization.CultureInfo.InvariantCulture), denominator)
            : new PeriodPart(int.Parse(text[..dash], System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(text[(dash + 1)..slash], System.Globalization.CultureInfo.InvariantCulture), denominator);
    }

    private int Boundary(int count, int numerator) => (int)(((long)count * numerator + Denominator - 1) / Denominator);

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return a;
    }
}
