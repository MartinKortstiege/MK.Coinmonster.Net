namespace CryptoManager.Net.Bots.Dca;

/// <summary>
/// Pure ladder geometry of ARCHITEKTUR §5.1/§5.2 - deviations, coverage and averaging-order margins - shared by the
/// planner, the validator and the preset factory so the formulas exist exactly once.
/// </summary>
public static class DcaLadder
{
    /// <summary>The last averaging order must lie less than 100 % from the anchor: a Long ladder at or beyond 100 %
    /// would need prices at or below zero, and a Short ladder covering a doubling of the price is meaningless for a
    /// leveraged position anyway (validation rule V01).</summary>
    public const decimal MaxCoveragePct = 100m;

    /// <summary>Stops summing above this value - the result is invalid anyway (≥ <see cref="MaxCoveragePct"/>), and
    /// stopping early keeps absurd out-of-range inputs from overflowing decimal.</summary>
    private const decimal OverflowGuardPct = 1_000_000m;

    /// <summary>Σ_{j=0}^{count-1} ratio^j (count = 0 -> 0).</summary>
    public static decimal GeometricSum(decimal ratio, int count)
    {
        decimal sum = 0;
        decimal term = 1;
        for (var j = 0; j < count; j++)
        {
            sum += term;
            if (sum > OverflowGuardPct)
            {
                return sum;
            }

            term *= ratio;
        }

        return sum;
    }

    /// <summary>d_i = s · Σ_{j=0}^{i-1} m_s^j for i = 1..count, in percent.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A deviation reaches <see cref="MaxCoveragePct"/>.</exception>
    public static IReadOnlyList<decimal> DeviationsPct(decimal stepPct, decimal stepMultiplier, int count)
    {
        var deviations = new decimal[count];
        decimal cumulative = 0;
        decimal increment = stepPct;
        for (var i = 0; i < count; i++)
        {
            cumulative += increment;
            if (cumulative >= MaxCoveragePct)
            {
                throw new ArgumentOutOfRangeException(nameof(stepPct),
                    $"Averaging order {i + 1} would lie {cumulative} % from the anchor (maximum < {MaxCoveragePct} %).");
            }

            deviations[i] = cumulative;
            increment *= stepMultiplier;
        }

        return deviations;
    }

    /// <summary>C = d_N - the distance of the last averaging order from the anchor in percent (0 without averaging
    /// orders). Never throws; values ≥ <see cref="MaxCoveragePct"/> are returned as-is for validation.</summary>
    public static decimal CoveragePct(decimal stepPct, decimal stepMultiplier, int count)
        => count <= 0 ? 0 : stepPct * GeometricSum(stepMultiplier, count);

    /// <summary>s = C / Σ_{j=0}^{N-1} m_s^j (ARCHITEKTUR §5.2) - used by the presets, which are defined by coverage.</summary>
    public static decimal StepForCoverage(decimal coveragePct, decimal stepMultiplier, int count)
        => count <= 0 ? 0 : coveragePct / GeometricSum(stepMultiplier, count);

    /// <summary>a_i = a_1 · m_a^{i-1} with a_1 = M_A / Σ_{j=0}^{N-1} m_a^j, so the margins sum up to
    /// <paramref name="totalMargin"/> (up to decimal precision).</summary>
    public static IReadOnlyList<decimal> AveragingMargins(decimal totalMargin, int count, decimal amountMultiplier)
    {
        if (count <= 0)
        {
            return [];
        }

        var margins = new decimal[count];
        var margin = totalMargin / GeometricSum(amountMultiplier, count);
        for (var i = 0; i < count; i++)
        {
            margins[i] = margin;
            margin *= amountMultiplier;
        }

        return margins;
    }
}
