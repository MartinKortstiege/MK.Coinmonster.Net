using System.Diagnostics;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Optimization;

public enum CandidateStatus
{
    /// <summary>Backtested and scored.</summary>
    Evaluated,

    /// <summary>Backtested, but beyond a hard limit (liquidated, drawdown, cycles, …) - no score.</summary>
    Excluded,

    /// <summary>The validator rejects the configuration (and the grid couldn't repair it) - never backtested.</summary>
    Invalid
}

/// <summary>One evaluated candidate - with everything needed to store, rank and later analyse it (PLAN §8).</summary>
/// <param name="Id">Order in which the job evaluated its candidates (ties of the ranking go to the lower id).</param>
/// <param name="RunKey">The <see cref="BacktestRunKey"/> of the evaluation - for the whole period the same key a
/// normal backtest of this configuration has.</param>
/// <param name="Metrics">Null when <see cref="CandidateStatus.Invalid"/>.</param>
/// <param name="Score">Only when <see cref="CandidateStatus.Evaluated"/>.</param>
/// <param name="ExclusionReason">German: why it is excluded or invalid.</param>
/// <param name="IssueCodes">Validator codes of its warnings (and errors), distinct.</param>
public sealed record CandidateEvaluation(
    int Id,
    ParameterVector Vector,
    PeriodPart Part,
    OptimizationStage Stage,
    DcaBotConfig Config,
    string ConfigHash,
    string RunKey,
    CandidateStatus Status,
    BacktestMetrics? Metrics,
    decimal? Score,
    string? ExclusionReason,
    IReadOnlyList<string> IssueCodes)
{
    /// <summary>Compute time of its backtest (zero when invalid) - for the analysis only, never an input.</summary>
    public TimeSpan Duration { get; init; }
}

/// <summary>An optimization job (PLAN §2): the template fixes pair, direction, leverage, margin mode and margin; the
/// series, funding, mark prices, rules and assumptions are the backtest's.</summary>
public sealed record OptimizationJob
{
    public required DcaBotConfig Template { get; init; }

    public required CandleSeries Candles { get; init; }

    public IReadOnlyList<FundingPoint>? Funding { get; init; }

    public CandleSeries? MarkPrices { get; init; }

    public required SymbolTradingRules Rules { get; init; }

    public required BacktestSettings Settings { get; init; }

    public OptimizationObjective Objective { get; init; } = new();

    /// <summary>Backtests to run (any part of the period counts as one; repeats and invalid candidates are free).</summary>
    public int Budget { get; init; } = 200;

    public ulong Seed { get; init; } = 1;

    /// <summary>Candidates per round of propose → evaluate → report. Fixed, NOT derived from the thread count - that
    /// is what keeps the result the same with 1 or 32 threads.</summary>
    /// <remarks>Tried 32 in O3 (BTCUSDT 1 year, "Gründlich"): 41 s instead of 173 s, but the best candidate fell from
    /// +308 % to −5 % - half the batches means half the generations of the evolutionary refinement, and the good region
    /// was only found after ~700 runs. Adaptivity beats parallelism here; at most 16 runs are in flight.</remarks>
    public int BatchSize { get; init; } = DefaultBatchSize;

    public const int DefaultBatchSize = 16;

    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    /// <summary>Null = <see cref="DefaultOptimizationStrategy"/> with <see cref="Budget"/> and <see cref="Seed"/>.</summary>
    public Func<ParameterSpace, IOptimizationStrategy>? StrategyFactory { get; init; }
}

/// <param name="Runs">Backtests run so far.</param>
/// <param name="Candidates">Evaluations so far, also invalid ones.</param>
/// <param name="Best">Best whole-period candidate so far.</param>
/// <param name="Remaining">Estimate from the time per run so far; null before the first run.</param>
/// <param name="NewEvaluations">The evaluations the last batch added, in id order - a host stores them batch by batch
/// (reported synchronously on the optimizer's thread, so a slow consumer slows the search).</param>
public sealed record OptimizationProgress(int Runs, int Budget, int Candidates, CandidateEvaluation? Best, TimeSpan Elapsed, TimeSpan? Remaining,
    IReadOnlyList<CandidateEvaluation> NewEvaluations);

/// <param name="Evaluations">Every distinct evaluation in <see cref="CandidateEvaluation.Id"/> order - also the
/// excluded and invalid ones (PLAN §8.1: they show which regions are bad).</param>
/// <param name="Ranking">Scored whole-period evaluations, best first.</param>
/// <param name="ParetoFront">The ranking's non-dominated candidates in profit vs. drawdown.</param>
/// <param name="Cancelled">Stopped by the token - everything up to the last complete batch is in the result.</param>
public sealed record OptimizationResult(
    ParameterSpace Space,
    IReadOnlyList<CandidateEvaluation> Evaluations,
    IReadOnlyList<CandidateEvaluation> Ranking,
    IReadOnlyList<CandidateEvaluation> ParetoFront,
    int Runs,
    bool Cancelled,
    TimeSpan Duration)
{
    public CandidateEvaluation? Best => Ranking.Count > 0 ? Ranking[0] : null;
}

/// <summary>
/// Runs an optimization (PLAN §5/§8): the strategy proposes a batch, the runner evaluates it in parallel on the ONE
/// shared series (metrics-only backtests with early abort, O1), reports it back in proposal order, and repeats until
/// the budget is used, the strategy is done or the token cancels. Pure apart from the stopwatch for the progress.
/// </summary>
/// <remarks>
/// <para>Deterministic: same job (seed included) → same evaluations, ids and ranking, whatever the thread count -
/// results are collected by position, never by completion, and the batch size is fixed.</para>
/// <para>Cache: every evaluation is identified by its <see cref="BacktestRunKey"/> (engine version, config hash, the
/// part's data fingerprint, assumptions, rules). A configuration proposed again - also via another vector the grid
/// maps to the same configuration - is answered from the cache and doesn't count as a run.</para>
/// </remarks>
public static class OptimizationRunner
{
    /// <summary>Proposals that don't lead to a run (repeats, invalid configurations) allowed per budgeted run before
    /// the search counts as exhausted.</summary>
    public const int MaxProposalsPerRun = 5;

    public static OptimizationResult Run(OptimizationJob job, IProgress<OptimizationProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Candles.Count == 0)
        {
            throw new ArgumentException("No candles to optimize on.", nameof(job));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(job.Budget);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(job.BatchSize);

        var stopwatch = Stopwatch.StartNew();
        var space = ParameterSpace.Create(job.Template, job.Candles.Open(0), job.Rules, BacktestAssumptions.CrossAccountEquity(job.Settings, job.Template));
        var strategy = job.StrategyFactory?.Invoke(space) ?? new DefaultOptimizationStrategy(space, job.Budget, job.Seed);
        var effectiveRules = BacktestRunner.EffectiveRules(job.Rules, job.Settings);
        var options = new BacktestRunOptions { MetricsOnly = true, MaxDrawdownPct = job.Objective.Limits.MaxDrawdownPct, StopAtLiquidation = true };
        var periods = new Dictionary<PeriodPart, Period>();

        var evaluations = new List<CandidateEvaluation>();
        var cache = new Dictionary<string, CandidateEvaluation>(StringComparer.Ordinal);
        CandidateEvaluation? best = null;
        var runs = 0;
        var proposals = 0;
        var cancelled = false;

        while (runs < job.Budget && proposals < job.Budget * MaxProposalsPerRun)
        {
            if (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            var requests = strategy.Propose(Math.Min(job.BatchSize, job.Budget - runs));
            if (requests.Count == 0)
            {
                break;
            }

            proposals += requests.Count;

            // Resolve sequentially (ids in proposal order): cached, a repeat within the batch, or new.
            var batch = new CandidateEvaluation?[requests.Count];
            var fresh = new List<Pending>();
            var freshByKey = new Dictionary<string, Pending>(StringComparer.Ordinal);
            var repeats = new List<(int Position, Pending Pending)>();
            for (var i = 0; i < requests.Count; i++)
            {
                var request = requests[i];
                var config = space.ToConfig(request.Vector);
                var hash = DcaConfigSchema.ComputeHash(config);
                var period = PeriodOf(request.Part);
                var key = BacktestRunKey.Compute(DcaEngine.EngineVersion, hash, period.Fingerprint, job.Settings, effectiveRules);
                if (cache.TryGetValue(key, out var known))
                {
                    batch[i] = known;
                }
                else if (freshByKey.TryGetValue(key, out var pending))
                {
                    repeats.Add((i, pending));
                }
                else
                {
                    pending = new Pending(evaluations.Count + fresh.Count, i, request, config, hash, key, period, space.Validate(request.Vector).Issues);
                    fresh.Add(pending);
                    freshByKey[key] = pending;
                }
            }

            var toRun = fresh.Where(p => !p.IsInvalid).ToList();
            try
            {
                Parallel.For(0, toRun.Count, new ParallelOptions { MaxDegreeOfParallelism = job.MaxDegreeOfParallelism, CancellationToken = ct },
                    k => toRun[k].Result = Evaluate(toRun[k], job, options, ct));
            }
            catch (OperationCanceledException)
            {
                cancelled = true; // the incomplete batch is dropped - the result ends with the last complete one
                break;
            }

            runs += toRun.Count;
            var added = new List<CandidateEvaluation>(fresh.Count);
            foreach (var pending in fresh)
            {
                var evaluation = pending.Result ?? Invalid(pending);
                evaluations.Add(evaluation);
                added.Add(evaluation);
                cache[pending.Key] = evaluation;
                batch[pending.Position] = evaluation;
                if (evaluation.Status == CandidateStatus.Evaluated && evaluation.Part.IsWhole && (best == null || evaluation.Score > best.Score))
                {
                    best = evaluation;
                }
            }

            foreach (var (position, pending) in repeats)
            {
                batch[position] = cache[pending.Key];
            }

            strategy.Report(batch.Select(e => e!).ToList());
            var elapsed = stopwatch.Elapsed;
            progress?.Report(new OptimizationProgress(runs, job.Budget, evaluations.Count, best, elapsed,
                runs > 0 ? elapsed / runs * Math.Max(0, job.Budget - runs) : null, added));
        }

        var ranking = evaluations
            .Where(e => e.Status == CandidateStatus.Evaluated && e.Part.IsWhole)
            .OrderByDescending(e => e.Score)
            .ThenBy(e => e.Id)
            .ToList();
        var front = ParetoFront.Of(ranking, e => e.Metrics!.NetProfitPct, e => e.Metrics!.MaxDrawdownPct);
        return new OptimizationResult(space, evaluations, ranking, front, runs, cancelled, stopwatch.Elapsed);

        Period PeriodOf(PeriodPart part)
        {
            if (!periods.TryGetValue(part, out var period))
            {
                period = Period.Of(job, part);
                periods[part] = period;
            }

            return period;
        }
    }

    private static CandidateEvaluation Evaluate(Pending pending, OptimizationJob job, BacktestRunOptions options, CancellationToken ct)
    {
        var period = pending.Period;
        var stopwatch = Stopwatch.StartNew();
        var result = BacktestRunner.Run(pending.Config, period.Candles, period.Funding, job.Rules, job.Settings, null, null, ct, period.MarkPrices, options);
        var score = job.Objective.Score(result.Metrics, pending.Issues, pending.Request.Part);
        return Create(pending, score.Score != null ? CandidateStatus.Evaluated : CandidateStatus.Excluded, result.Metrics, score.Score, score.ExclusionReason)
            with { Duration = stopwatch.Elapsed };
    }

    private static CandidateEvaluation Invalid(Pending pending)
        => Create(pending, CandidateStatus.Invalid, null, null,
            string.Join(" ", pending.Issues.Where(i => i.Severity == ValidationSeverity.Error).Select(i => $"{i.Code}: {i.Message}")));

    private static CandidateEvaluation Create(Pending pending, CandidateStatus status, BacktestMetrics? metrics, decimal? score, string? reason)
        => new(pending.Id, pending.Request.Vector, pending.Request.Part, pending.Request.Stage, pending.Config, pending.Hash, pending.Key, status, metrics, score,
            reason, pending.Issues.Select(i => i.Code).Distinct().ToList());

    private sealed class Pending(int id, int position, CandidateRequest request, DcaBotConfig config, string hash, string key, Period period,
        IReadOnlyList<ValidationIssue> issues)
    {
        public int Id { get; } = id;

        public int Position { get; } = position;

        public CandidateRequest Request { get; } = request;

        public DcaBotConfig Config { get; } = config;

        public string Hash { get; } = hash;

        public string Key { get; } = key;

        public Period Period { get; } = period;

        public IReadOnlyList<ValidationIssue> Issues { get; } = issues;

        public bool IsInvalid => Issues.Any(i => i.Severity == ValidationSeverity.Error);

        public CandidateEvaluation? Result { get; set; }
    }

    /// <summary>The data of one part of the period - funding and mark prices cut at its end, so its fingerprint (and
    /// run key) is the one a normal backtest of that shorter period would have.</summary>
    private sealed record Period(CandleSeries Candles, IReadOnlyList<FundingPoint>? Funding, CandleSeries? MarkPrices, string Fingerprint)
    {
        public static Period Of(OptimizationJob job, PeriodPart part)
        {
            if (part.IsWhole)
            {
                return new Period(job.Candles, job.Funding, job.MarkPrices, BacktestRunner.Fingerprint(job.Candles, job.Funding, job.Settings, job.MarkPrices));
            }

            var candles = part.Of(job.Candles);
            var end = candles.LastOpenTime!.Value + candles.Interval;
            var funding = PeriodPart.FundingUntil(job.Funding, end);
            var marks = job.MarkPrices is { } allMarks ? PeriodPart.Until(allMarks, end) : null;
            return new Period(candles, funding, marks, BacktestRunner.Fingerprint(candles, funding, job.Settings, marks));
        }
    }
}
