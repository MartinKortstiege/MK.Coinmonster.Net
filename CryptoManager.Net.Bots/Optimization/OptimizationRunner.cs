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

    /// <summary>Start of its part of the period (the part's first candle).</summary>
    public DateTime From { get; init; }

    /// <summary>End of its part, exclusive.</summary>
    public DateTime To { get; init; }
}

/// <summary>Which phase a progress report belongs to.</summary>
public enum OptimizationPhase
{
    /// <summary>The strategy's search, within <see cref="OptimizationJob.Budget"/>.</summary>
    Search,

    /// <summary>O4: the finalists' checks (walk-forward sections, test section, staggered starts, neighbours) - on top
    /// of the budget; DCA-19 also the static twins of dynamic finalists.</summary>
    Robustness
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

    /// <summary>O4: walk-forward, staggered starts and neighbours for the finalists; null = the search alone (O3).</summary>
    public RobustnessSettings? Robustness { get; init; }

    /// <summary>I4: the indicator features of every candidate the template's conditions allow
    /// (<see cref="ParameterSpace.FeatureUniverse"/>), computed once over the history and the period. Needed when the
    /// template has conditions; each run reads a view on it.</summary>
    public IFeatureContextSource? MarketContext { get; init; }

    /// <summary>Also evaluate the template itself, exactly as given (<see cref="OptimizationStage.Template"/>): on the
    /// optimization part and, with walk-forward, on the test section - before the search and outside its budget, so even a
    /// cancelled job can be compared with it. It competes in the ranking like any candidate; the strategy never learns
    /// from it.</summary>
    public bool CompareTemplate { get; init; }

    /// <summary>The parts of the period the job evaluates on.</summary>
    public WalkForwardPlan Plan => WalkForwardPlan.For(Robustness);

    /// <summary>The objective's version plus the robustness checks' - stored with the job; scores of different versions
    /// are not comparable.</summary>
    public string ScoringVersion => Robustness is { } robustness ? $"{Objective.Version}/{RobustScore.Version}/{robustness.Label}" : Objective.Version;
}

/// <param name="Runs">Backtests run so far.</param>
/// <param name="Budget">The search's budget - in the robustness phase the runs done plus those of the checks still to
/// come.</param>
/// <param name="Candidates">Evaluations so far, also invalid ones.</param>
/// <param name="Best">Best candidate on the optimization part so far.</param>
/// <param name="Remaining">Estimate from the time per run so far; null before the first run.</param>
/// <param name="NewEvaluations">The evaluations the last batch added, in id order - a host stores them batch by batch
/// (reported synchronously on the optimizer's thread, so a slow consumer slows the search).</param>
public sealed record OptimizationProgress(int Runs, int Budget, int Candidates, CandidateEvaluation? Best, TimeSpan Elapsed, TimeSpan? Remaining,
    IReadOnlyList<CandidateEvaluation> NewEvaluations)
{
    public OptimizationPhase Phase { get; init; }
}

/// <param name="Evaluations">Every distinct evaluation in <see cref="CandidateEvaluation.Id"/> order - also the
/// excluded and invalid ones (PLAN §8.1: they show which regions are bad).</param>
/// <param name="Ranking">The job's ranking, best first: without robustness checks the scored evaluations on the
/// optimization part; with them the ranked finalists' evaluations there, in <see cref="Finalists"/>' order.</param>
/// <param name="ParetoFront">The non-dominated candidates on the optimization part in profit vs. drawdown.</param>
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

    /// <summary>O4: the finalists with their checks - ranked ones first (<see cref="CandidateRobustness.Order"/>).
    /// Empty without robustness checks, and when the job was cancelled before they finished (the ranking is then the
    /// search's).</summary>
    public IReadOnlyList<CandidateRobustness> Finalists { get; init; } = [];

    public WalkForwardPlan Plan { get; init; } = WalkForwardPlan.For(null);

    /// <summary>The template on the optimization part (<see cref="OptimizationJob.CompareTemplate"/>); null without.</summary>
    public CandidateEvaluation? Template { get; init; }

    /// <summary>The template on the walk-forward test section; null without walk-forward or comparison.</summary>
    public CandidateEvaluation? TemplateTest { get; init; }

    /// <summary>DCA-19: a dynamic template's static twin on its parts; null for a static template or without comparison.</summary>
    public StaticTwin? TemplateTwin { get; init; }
}

/// <summary>
/// Runs an optimization (PLAN §5/§8): the strategy proposes a batch, the runner evaluates it in parallel on the ONE
/// shared series (metrics-only backtests with early abort, O1), reports it back in proposal order, and repeats until
/// the budget is used, the strategy is done or the token cancels. With <see cref="OptimizationJob.Robustness"/> (O4)
/// the search runs on the plan's optimization part, and its best distinct results then get the checks of PLAN §6 on
/// top of the budget (<see cref="CandidateRobustness"/>). Pure apart from the stopwatch for the progress.
/// </summary>
/// <remarks>
/// <para>Deterministic: same job (seed included) → same evaluations, ids and ranking, whatever the thread count -
/// results are collected by position, never by completion, and the search's batch size is fixed. The checks need no
/// feedback, so their batches may be as large as the threads allow without changing anything.</para>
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
        var plan = job.Plan;
        var main = plan.Main;
        var space = ParameterSpace.Create(job.Template, job.Candles.Open(0), job.Rules, BacktestAssumptions.CrossAccountEquity(job.Settings, job.Template),
            indicatorsAvailable: job.MarketContext != null);
        if (space.Conditions.Count > 0 && job.MarketContext == null)
        {
            throw new ArgumentException("The template's indicator conditions need the job's market context (features).", nameof(job));
        }
        var strategy = job.StrategyFactory?.Invoke(space) ?? new DefaultOptimizationStrategy(space, job.Budget, job.Seed, main);
        var effectiveRules = BacktestRunner.EffectiveRules(job.Rules, job.Settings);
        var options = new BacktestRunOptions { MetricsOnly = true, MaxDrawdownPct = job.Objective.Limits.MaxDrawdownPct, StopAtLiquidation = true };
        var periods = new Dictionary<PeriodPart, Period>();

        var evaluations = new List<CandidateEvaluation>();
        var cache = new Dictionary<string, CandidateEvaluation>(StringComparer.Ordinal);
        CandidateEvaluation? best = null;
        var runs = 0;
        var proposals = 0;
        var cancelled = false;

        // The user's own setting first (outside the budget: the search's runs are counted after it). A dynamic template also
        // as its static twin on the same parts (DCA-19).
        CandidateEvaluation? template = null;
        CandidateEvaluation? templateTest = null;
        StaticTwin? templateTwin = null;
        if (job.CompareTemplate)
        {
            var vector = space.FromConfig(job.Template);
            List<CandidateRequest> compare = [new(vector, main, OptimizationStage.Template) { Config = job.Template }];
            if (plan.Test is { } test)
            {
                compare.Add(new CandidateRequest(vector, test, OptimizationStage.Template) { Config = job.Template });
            }

            var ownCount = compare.Count;
            if (DcaDynamics.IsDynamic(job.Template))
            {
                compare.AddRange(StaticTwin.Requests(job.Template, main, plan.Test is { } twinTest ? [twinTest] : [], space));
            }

            if (ct.IsCancellationRequested || RunBatch(compare, OptimizationPhase.Search, () => job.Budget + compare.Count) is not { } compared)
            {
                cancelled = true;
            }
            else
            {
                template = compared[0];
                templateTest = ownCount > 1 ? compared[1] : null;
                templateTwin = compared.Length > ownCount ? StaticTwin.Of(compared[ownCount..], plan.Test != null ? 1 : 0, plan.Test != null) : null;
            }
        }

        var templateRuns = runs;
        while (!cancelled && runs - templateRuns < job.Budget && proposals < job.Budget * MaxProposalsPerRun)
        {
            if (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            var requests = strategy.Propose(Math.Min(job.BatchSize, job.Budget - (runs - templateRuns)));
            if (requests.Count == 0)
            {
                break;
            }

            proposals += requests.Count;
            if (RunBatch(requests, OptimizationPhase.Search, () => job.Budget + templateRuns) is not { } batch)
            {
                cancelled = true; // the incomplete batch is dropped - the result ends with the last complete one
                break;
            }

            strategy.Report(batch);
        }

        var ranking = evaluations
            .Where(e => e.Status == CandidateStatus.Evaluated && e.Part == main)
            .OrderByDescending(e => e.Score)
            .ThenBy(e => e.Id)
            .ToList();
        var front = ParetoFront.Of(ranking, e => e.Metrics!.NetProfitPct, e => e.Metrics!.MaxDrawdownPct);

        IReadOnlyList<CandidateRobustness> finalists = [];
        if (job.Robustness is { } robustness && !cancelled && ranking.Count > 0)
        {
            // In waves until enough passed: first the checks that exclude (sections, test, starts - cheap), then the
            // neighbours (~20 runs each) only for those that passed.
            var pool = DistinctResults(ranking).Take(robustness.MaxCandidates).ToList();
            var assembled = new List<CandidateRobustness>();
            var passedCount = 0;
            var next = 0;
            while (!cancelled && passedCount < robustness.Finalists && next < pool.Count)
            {
                var wave = pool.Skip(next).Take(robustness.Finalists - passedCount).Select(f => FinalistChecks.Of(f, plan)).ToList();
                next += wave.Count;
                if (RunChecks(wave.SelectMany(c => c.Basic).ToList()) is not { } basic)
                {
                    cancelled = true;
                    break;
                }

                var offset = 0;
                foreach (var check in wave)
                {
                    check.BasicResults = basic.GetRange(offset, check.Basic.Count);
                    offset += check.Basic.Count;
                }

                var passed = wave.Where(c => c.Assemble(robustness.WalkForward).IsRanked).ToList();
                foreach (var check in passed.Where(_ => robustness.Neighbors))
                {
                    check.Neighbors = FinalistChecks.NeighborsOf(check.Main, plan, space);
                }

                if (RunChecks(passed.SelectMany(c => c.Neighbors).ToList()) is not { } neighbors)
                {
                    cancelled = true;
                    break;
                }

                offset = 0;
                foreach (var check in passed)
                {
                    check.NeighborResults = neighbors.GetRange(offset, check.Neighbors.Count);
                    offset += check.Neighbors.Count;
                }

                foreach (var finalist in wave.Select(c => c.Assemble(robustness.WalkForward)))
                {
                    assembled.Add(finalist);
                    passedCount += finalist.IsRanked ? 1 : 0;
                }
            }

            if (!cancelled)
            {
                finalists = CandidateRobustness.Order(assembled);
                ranking = finalists.Where(f => f.IsRanked).Select(f => f.Main).ToList();

                // DCA-19: every ranked dynamic finalist as its static twin on the same parts - after the checks, so they
                // never decide who is a finalist.
                var dynamic = finalists.Where(f => f.IsRanked && DcaDynamics.IsDynamic(f.Main.Config)).ToList();
                var twinParts = plan.Sections.Concat(plan.Starts).ToList();
                var twinRequests = dynamic.Select(f => StaticTwin.Requests(f.Main.Config, f.Main.Part, twinParts, space)).ToList();
                if (RunChecks(twinRequests.SelectMany(r => r).ToList()) is { } twins)
                {
                    var twinsByFinalist = new Dictionary<CandidateRobustness, StaticTwin>();
                    var offset = 0;
                    for (var i = 0; i < dynamic.Count; i++)
                    {
                        twinsByFinalist[dynamic[i]] = StaticTwin.Of(twins.GetRange(offset, twinRequests[i].Count), plan.Sections.Count, robustness.WalkForward);
                        offset += twinRequests[i].Count;
                    }

                    finalists = finalists.Select(f => twinsByFinalist.TryGetValue(f, out var twin) ? f with { Twin = twin } : f).ToList();
                }
                else
                {
                    cancelled = true; // the finalists stay, without twins
                }
            }
        }

        return new OptimizationResult(space, evaluations, ranking, front, runs, cancelled, stopwatch.Elapsed)
        {
            Finalists = finalists,
            Plan = plan,
            Template = template,
            TemplateTest = templateTest,
            TemplateTwin = templateTwin
        };

        // The checks' requests in batches as large as the threads allow (no feedback - the result doesn't depend on it).
        List<CandidateEvaluation>? RunChecks(List<CandidateRequest> requests)
        {
            var planned = runs + CountNewRuns(requests);
            var batchSize = Math.Max(job.BatchSize, 2 * job.MaxDegreeOfParallelism);
            var results = new List<CandidateEvaluation>(requests.Count);
            for (var start = 0; start < requests.Count; start += batchSize)
            {
                if (ct.IsCancellationRequested
                    || RunBatch(requests.GetRange(start, Math.Min(batchSize, requests.Count - start)), OptimizationPhase.Robustness, () => planned) is not { } batch)
                {
                    return null;
                }

                results.AddRange(batch);
            }

            return results;
        }

        // Evaluates one batch (null = cancelled, the batch is dropped) and reports the progress. Resolved sequentially,
        // so ids follow the request order: cached, a repeat within the batch, or new.
        CandidateEvaluation[]? RunBatch(IReadOnlyList<CandidateRequest> requests, OptimizationPhase phase, Func<int> budget)
        {
            var batch = new CandidateEvaluation?[requests.Count];
            var fresh = new List<Pending>();
            var freshByKey = new Dictionary<string, Pending>(StringComparer.Ordinal);
            var repeats = new List<(int Position, Pending Pending)>();
            for (var i = 0; i < requests.Count; i++)
            {
                var request = requests[i];
                var config = request.Config ?? space.ToConfig(request.Vector);
                var hash = DcaConfigSchema.ComputeHash(config);
                var period = PeriodOf(request.Part);
                var context = ContextOf(config);
                var key = BacktestRunKey.Compute(DcaEngine.EngineVersion, DcaDynamics.RunHash(config), period.Fingerprint, job.Settings, effectiveRules,
                    context?.Identity);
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
                    pending = new Pending(evaluations.Count + fresh.Count, i, request, config, hash, key, period, space.Validate(config).Issues)
                        { MarketContext = context };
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
                return null;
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
                if (evaluation.Status == CandidateStatus.Evaluated && evaluation.Part == main && (best == null || evaluation.Score > best.Score))
                {
                    best = evaluation;
                }
            }

            foreach (var (position, pending) in repeats)
            {
                batch[position] = cache[pending.Key];
            }

            var elapsed = stopwatch.Elapsed;
            var total = budget();
            progress?.Report(new OptimizationProgress(runs, total, evaluations.Count, best, elapsed,
                runs > 0 ? elapsed / runs * Math.Max(0, total - runs) : null, added) { Phase = phase });
            return batch.Select(e => e!).ToArray();
        }

        // The view on the job's features a configuration reads (I4); null without conditions.
        IMarketContextProvider? ContextOf(DcaBotConfig config)
        {
            var features = Gates.IndicatorGates.RequiredFeatures(config);
            return features.Count == 0 ? null : job.MarketContext!.For(features.ToList());
        }

        // Runs the checks will add: distinct new keys of valid configurations.
        int CountNewRuns(IEnumerable<CandidateRequest> requests)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var request in requests)
            {
                var config = request.Config ?? space.ToConfig(request.Vector);
                var key = BacktestRunKey.Compute(DcaEngine.EngineVersion, DcaDynamics.RunHash(config), PeriodOf(request.Part).Fingerprint, job.Settings,
                    effectiveRules, ContextOf(config)?.Identity);
                if (!cache.ContainsKey(key) && !space.Validate(config).Issues.Any(i => i.Severity == ValidationSeverity.Error))
                {
                    keys.Add(key);
                }
            }

            return keys.Count;
        }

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

    /// <summary>The best of the ranking with distinct metrics - candidates differing only in settings that never acted
    /// would get the same checks for nothing.</summary>
    private static IEnumerable<CandidateEvaluation> DistinctResults(IEnumerable<CandidateEvaluation> ranking)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var evaluation in ranking)
        {
            if (seen.Add(BacktestResultSerializer.SerializeMetrics(evaluation.Metrics!)))
            {
                yield return evaluation;
            }
        }
    }

    /// <summary>The evaluations a finalist's checks ask for, in a fixed order: the walk-forward sections (the last is
    /// the test) and the staggered starts (<see cref="Basic"/>), then - only if those passed - the neighbours.</summary>
    private sealed class FinalistChecks(CandidateEvaluation main, int sections, IReadOnlyList<CandidateRequest> basic)
    {
        public CandidateEvaluation Main { get; } = main;

        public IReadOnlyList<CandidateRequest> Basic { get; } = basic;

        public IReadOnlyList<CandidateEvaluation> BasicResults { get; set; } = [];

        public IReadOnlyList<CandidateRequest> Neighbors { get; set; } = [];

        public IReadOnlyList<CandidateEvaluation> NeighborResults { get; set; } = [];

        /// <summary>The checks run the finalist's own configuration - for the template (<see cref="OptimizationStage.Template"/>)
        /// not its grid point; for every other candidate that is the same.</summary>
        public static FinalistChecks Of(CandidateEvaluation main, WalkForwardPlan plan)
        {
            var requests = new List<CandidateRequest>();
            for (var k = 0; k < plan.Sections.Count; k++)
            {
                requests.Add(new CandidateRequest(main.Vector, plan.Sections[k], k == plan.Sections.Count - 1 ? OptimizationStage.Test : OptimizationStage.WalkForward)
                    { Config = main.Config });
            }

            requests.AddRange(plan.Starts.Select(start => new CandidateRequest(main.Vector, start, OptimizationStage.StaggeredStart) { Config = main.Config }));
            return new FinalistChecks(main, plan.Sections.Count, requests);
        }

        /// <summary>± one grid step in each dimension, each distinct configuration once, in dimension order.</summary>
        public static IReadOnlyList<CandidateRequest> NeighborsOf(CandidateEvaluation main, WalkForwardPlan plan, ParameterSpace space)
        {
            var requests = new List<CandidateRequest>();
            var seen = new HashSet<string>(StringComparer.Ordinal) { main.ConfigHash };
            for (var d = 0; d < space.Dimensions.Count; d++)
            {
                foreach (var delta in (int[])[-1, 1])
                {
                    var index = main.Vector[d] + delta;
                    if (index < 0 || index >= space.Dimensions[d].Count)
                    {
                        continue;
                    }

                    var neighbor = main.Vector.With(d, index);
                    if (seen.Add(space.ConfigHash(neighbor)))
                    {
                        requests.Add(new CandidateRequest(neighbor, plan.Main, OptimizationStage.Neighbor));
                    }
                }
            }

            return requests;
        }

        public CandidateRobustness Assemble(bool walkForward)
        {
            var sectionResults = BasicResults.Take(sections).ToList();
            return CandidateRobustness.Create(Main, sectionResults, walkForward ? sectionResults[^1] : null, BasicResults.Skip(sections).ToList(), NeighborResults,
                walkForward);
        }
    }

    private static CandidateEvaluation Evaluate(Pending pending, OptimizationJob job, BacktestRunOptions options, CancellationToken ct)
    {
        var period = pending.Period;
        var stopwatch = Stopwatch.StartNew();
        var result = BacktestRunner.Run(pending.Config, period.Candles, period.Funding, job.Rules, job.Settings, pending.MarketContext, null, ct, period.MarkPrices,
            options);
        var score = job.Objective.Score(result.Metrics, pending.Issues, pending.Request.Part);
        return Create(pending, score.Score != null ? CandidateStatus.Evaluated : CandidateStatus.Excluded, result.Metrics, score.Score, score.ExclusionReason)
            with { Duration = stopwatch.Elapsed };
    }

    private static CandidateEvaluation Invalid(Pending pending)
        => Create(pending, CandidateStatus.Invalid, null, null,
            string.Join(" ", pending.Issues.Where(i => i.Severity == ValidationSeverity.Error).Select(i => $"{i.Code}: {i.Message}")));

    private static CandidateEvaluation Create(Pending pending, CandidateStatus status, BacktestMetrics? metrics, decimal? score, string? reason)
        => new(pending.Id, pending.Request.Vector, pending.Request.Part, pending.Request.Stage, pending.Config, pending.Hash, pending.Key, status, metrics, score,
            reason, pending.Issues.Select(i => i.Code).Distinct().ToList()) { From = pending.Period.From, To = pending.Period.To };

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

        /// <summary>The features the configuration reads (I4); null without conditions.</summary>
        public IMarketContextProvider? MarketContext { get; init; }

        public CandidateEvaluation? Result { get; set; }
    }

    /// <summary>The data of one part of the period - funding and mark prices cut to it, so its fingerprint (and run key)
    /// is the one a normal backtest of that shorter period would have.</summary>
    private sealed record Period(CandleSeries Candles, IReadOnlyList<FundingPoint>? Funding, CandleSeries? MarkPrices, string Fingerprint)
    {
        public DateTime From => Candles.FirstOpenTime ?? default;

        public DateTime To => Candles.Count > 0 ? Candles.LastOpenTime!.Value + Candles.Interval : default;

        public static Period Of(OptimizationJob job, PeriodPart part)
        {
            if (part.IsWhole)
            {
                return new Period(job.Candles, job.Funding, job.MarkPrices, BacktestRunner.Fingerprint(job.Candles, job.Funding, job.Settings, job.MarkPrices));
            }

            var (candles, funding, marks) = PartData.Of(job, part);
            return new Period(candles, funding, marks, BacktestRunner.Fingerprint(candles, funding, job.Settings, marks));
        }
    }
}

/// <summary>A part's candles with the funding and mark prices of the same time - shared by the runner and the market
/// features.</summary>
internal static class PartData
{
    /// <summary>A prefix keeps everything before its end, as before O4 (same fingerprints); a later part only what lies
    /// inside it.</summary>
    public static (CandleSeries Candles, IReadOnlyList<FundingPoint>? Funding, CandleSeries? MarkPrices) Of(OptimizationJob job, PeriodPart part)
    {
        var candles = part.Of(job.Candles);
        if (candles.Count == 0)
        {
            throw new ArgumentException($"No candles in part {part} of the period.", nameof(part));
        }

        var from = part.IsPrefix ? DateTime.MinValue : candles.FirstOpenTime!.Value;
        var end = candles.LastOpenTime!.Value + candles.Interval;
        var funding = PeriodPart.FundingBetween(job.Funding, from, end);
        var marks = job.MarkPrices is { } allMarks ? PeriodPart.Between(allMarks, from, end) : null;
        return (candles, funding, marks);
    }
}
