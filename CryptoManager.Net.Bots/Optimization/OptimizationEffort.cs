namespace CryptoManager.Net.Bots.Optimization;

/// <summary>"Aufwand" of a job (PLAN_Bot-Optimierer.md §2): how many backtests it may run.</summary>
public enum OptimizationEffort
{
    /// <summary>"Schnell", 200 runs.</summary>
    Quick,

    /// <summary>"Gründlich", 1 000 runs.</summary>
    Thorough,

    /// <summary>"Intensiv", 3 000 runs.</summary>
    Intensive
}

public static class OptimizationEfforts
{
    /// <summary>Wall-clock seconds per simulated year of all runs with <see cref="CalibrationThreads"/> runs in flight -
    /// measured live in O3 (BTCUSDT 1 year, "Gründlich", Debug build, 16 cores with SMT): 173 s for 196 simulated
    /// years, waiting for the slowest run of every batch included.</summary>
    public const double WallSecondsPerSimulatedYear = 0.9;

    public const int CalibrationThreads = 16;

    /// <summary>Share of <see cref="FullRunEquivalents"/> a job typically really simulates: liquidated candidates and
    /// early aborts end before the end of their part (O3: 196 of 688 years). The estimate's lower end.</summary>
    public const double TypicalShareSimulated = 0.25;

    public static IReadOnlyList<OptimizationEffort> All { get; } = Enum.GetValues<OptimizationEffort>();

    public static int Budget(OptimizationEffort effort) => effort switch
    {
        OptimizationEffort.Quick => 200,
        OptimizationEffort.Thorough => 1000,
        _ => 3000
    };

    public static string Label(OptimizationEffort effort) => effort switch
    {
        OptimizationEffort.Quick => "Schnell",
        OptimizationEffort.Thorough => "Gründlich",
        _ => "Intensiv"
    };

    /// <summary>
    /// Rough duration of a job with <see cref="DefaultOptimizationStrategy"/>: at most every run simulates its whole part
    /// of the period (<see cref="FullRunEquivalents"/>) - <c>Max</c>; typically liquidated candidates end early -
    /// <c>Min</c>. Runs in flight are the threads, at most a batch; fewer than
    /// <see cref="CalibrationThreads"/> scale linearly.
    /// </summary>
    public static (TimeSpan Min, TimeSpan Max) EstimateDuration(int budget, double days, int threads)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        var inFlight = Math.Clamp(threads, 1, OptimizationJob.DefaultBatchSize);
        var years = FullRunEquivalents(budget) * Math.Max(days, 0) / 365;
        var max = TimeSpan.FromSeconds(years * WallSecondsPerSimulatedYear * CalibrationThreads / inFlight);
        return (max * TypicalShareSimulated, max);
    }

    /// <summary>The budget's runs weighted by the part of the period they cover - the sample of
    /// <see cref="DefaultOptimizationStrategy.SampleShare"/> plus the template on ⅓, the best third of it on ⅔, the
    /// best third of those whole, the rest of the budget whole (refinement). Assumes every candidate is valid.</summary>
    public static double FullRunEquivalents(int budget)
    {
        var sample = Math.Max(6, (int)Math.Round(budget * DefaultOptimizationStrategy.SampleShare)) + 1;
        var narrowed = (sample + 2) / 3;
        var final = (narrowed + 2) / 3;
        var halving = sample + narrowed + final;
        if (halving >= budget)
        {
            return budget / 3.0;
        }

        return sample / 3.0 + narrowed * 2 / 3.0 + final + (budget - halving);
    }
}
