using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Optimization;

/// <summary>Which step of the search an evaluation belongs to (PLAN §5) - stored with it for the later analysis.</summary>
public enum OptimizationStage
{
    /// <summary>Successive halving, first third of the period.</summary>
    Screening,

    /// <summary>Successive halving, two thirds.</summary>
    Narrowing,

    /// <summary>Successive halving, the whole optimization part.</summary>
    Final,

    /// <summary>Evolutionary refinement, the whole optimization part.</summary>
    Refinement,

    /// <summary>O4: a finalist on one walk-forward section alone (1..N−1).</summary>
    WalkForward,

    /// <summary>O4: a finalist on the walk-forward test section N - never seen by the search.</summary>
    Test,

    /// <summary>O4: a finalist on the optimization part, started later.</summary>
    StaggeredStart,

    /// <summary>O4: a neighbour of a finalist (± one grid step in one parameter) on the optimization part.</summary>
    Neighbor,

    /// <summary>The template itself, exactly as it was in the panel (not its nearest grid point), on the optimization
    /// part and - with walk-forward - the test section: the user's own setting to compare with, outside the budget.</summary>
    Template,

    /// <summary>DCA-19: a dynamic finalist (or dynamic template) as its static twin (<see cref="DcaDynamics.ToStatic"/>) on
    /// the same parts as its checks - outside the budget, without neighbours.</summary>
    StaticTwin
}

/// <summary>One evaluation a strategy asks for: a candidate on a part of the period.</summary>
public sealed record CandidateRequest(ParameterVector Vector, PeriodPart Part, OptimizationStage Stage)
{
    /// <summary>The configuration to run instead of the vector's - the exact template, or a candidate's checks running what
    /// it ran (<see cref="CandidateEvaluation.Config"/>); null = <see cref="ParameterSpace.ToConfig"/> of the vector. Not
    /// repaired on the grid: what the validator rejects stays invalid.</summary>
    public DcaBotConfig? Config { get; init; }
}

/// <summary>
/// Proposes candidates and learns from their results (PLAN §5). The runner calls <see cref="Propose"/>, evaluates the
/// batch, and reports it back in the same order before it asks again - a strategy only depends on its seed and the
/// reported results, so the search is reproducible. Exchangeable (later e.g. Bayes/TPE).
/// </summary>
public interface IOptimizationStrategy
{
    /// <summary>Up to <paramref name="maxCount"/> next candidates; empty = done.</summary>
    IReadOnlyList<CandidateRequest> Propose(int maxCount);

    /// <summary>The evaluations of the last proposal, in its order. A configuration evaluated before (also under
    /// another vector) comes back as that earlier evaluation.</summary>
    void Report(IReadOnlyList<CandidateEvaluation> evaluations);
}

/// <summary>Latin hypercube sample: in every dimension each of <c>count</c> equal strata of the grid gets exactly one
/// candidate - spread evenly, unlike plain random points.</summary>
public static class LatinHypercube
{
    public static IReadOnlyList<ParameterVector> Sample(ParameterSpace space, int count, DeterministicRandom random)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var columns = new int[space.Dimensions.Count][];
        for (var d = 0; d < columns.Length; d++)
        {
            var size = space.Dimensions[d].Count;
            var column = new int[count];
            for (var i = 0; i < count; i++)
            {
                var position = (i + random.NextDouble()) / count; // a random point inside stratum i
                column[i] = Math.Min(size - 1, (int)(position * size));
            }

            random.Shuffle(column);
            columns[d] = column;
        }

        return Enumerable.Range(0, count).Select(i => new ParameterVector(columns.Select(column => column[i]))).ToList();
    }
}

/// <summary>
/// Successive halving (PLAN §5 "grob sieben"): all candidates on the first third of the optimization part, the best
/// third of them on two thirds, the best third of those on all of it - most candidates never cost a full run.
/// Candidates that are invalid or excluded drop out.
/// </summary>
public sealed class SuccessiveHalvingStrategy : IOptimizationStrategy
{
    private readonly (PeriodPart Part, OptimizationStage Stage)[] _steps;
    private readonly List<CandidateEvaluation> _final = [];
    private List<ParameterVector> _candidates;
    private CandidateEvaluation?[] _results;
    private int _step;
    private int _proposed;
    private int _reported;

    /// <param name="main">The optimization part (<see cref="WalkForwardPlan.Main"/>): the whole period, or with
    /// walk-forward its training sections.</param>
    public SuccessiveHalvingStrategy(IEnumerable<ParameterVector> candidates, PeriodPart? main = null)
    {
        var whole = main ?? PeriodPart.Whole;
        _steps = [(whole.PrefixOf(1, 3), OptimizationStage.Screening), (whole.PrefixOf(2, 3), OptimizationStage.Narrowing), (whole, OptimizationStage.Final)];
        _candidates = candidates.ToList();
        _results = new CandidateEvaluation?[_candidates.Count];
    }

    /// <summary>The parts of the period it evaluates on without walk-forward: ⅓, ⅔, whole.</summary>
    public static IReadOnlyList<PeriodPart> Parts { get; } = WalkForwardPlan.For(null).Halving;

    public bool IsFinished => _step >= _steps.Length || _candidates.Count == 0;

    /// <summary>The whole-period evaluations of the survivors.</summary>
    public IReadOnlyList<CandidateEvaluation> Final => _final;

    public IReadOnlyList<CandidateRequest> Propose(int maxCount)
    {
        if (IsFinished || _proposed > _reported)
        {
            return [];
        }

        var count = Math.Min(maxCount, _candidates.Count - _proposed);
        var (part, stage) = _steps[_step];
        var requests = _candidates.Skip(_proposed).Take(count).Select(v => new CandidateRequest(v, part, stage)).ToList();
        _proposed += requests.Count;
        return requests;
    }

    public void Report(IReadOnlyList<CandidateEvaluation> evaluations)
    {
        foreach (var evaluation in evaluations)
        {
            _results[_reported++] = evaluation;
        }

        if (_reported < _candidates.Count)
        {
            return;
        }

        // The step is complete: the best third goes on (two vectors of the same configuration count once).
        var ranked = _results
            .OfType<CandidateEvaluation>()
            .Where(e => e.Status == CandidateStatus.Evaluated)
            .DistinctBy(e => e.Id)
            .OrderByDescending(e => e.Score)
            .ThenBy(e => e.Id)
            .ToList();
        if (_step == _steps.Length - 1)
        {
            _final.AddRange(ranked);
        }

        _step++;
        _candidates = ranked.Take(Math.Max(1, (ranked.Count + 2) / 3)).Select(e => e.Vector).ToList();
        _results = new CandidateEvaluation?[_candidates.Count];
        _proposed = 0;
        _reported = 0;
    }
}

/// <summary>
/// Evolutionary refinement (PLAN §5 "verfeinern"): children of the best candidates so far - a tournament picks the
/// parents, half of the children cross two parents per dimension, every child moves one to three parameters by ±1–2
/// grid steps. Always on the whole optimization part; configurations already known are never proposed again.
/// </summary>
public sealed class EvolutionaryStrategy : IOptimizationStrategy
{
    public const int PopulationSize = 8;
    private const int AttemptsPerChild = 50;

    private readonly ParameterSpace _space;
    private readonly DeterministicRandom _random;
    private readonly PeriodPart _main;
    private readonly List<CandidateEvaluation> _population = [];
    private readonly HashSet<string> _known;

    /// <param name="seeds">Evaluations to start from - ones on the whole optimization part rank before shortened ones.</param>
    /// <param name="knownHashes">Configurations evaluated before (not to be proposed again).</param>
    /// <param name="main">The optimization part (<see cref="WalkForwardPlan.Main"/>), null = the whole period.</param>
    public EvolutionaryStrategy(ParameterSpace space, DeterministicRandom random, IEnumerable<CandidateEvaluation> seeds, IEnumerable<string>? knownHashes = null,
        PeriodPart? main = null)
    {
        _space = space;
        _random = random;
        _main = main ?? PeriodPart.Whole;
        _known = new HashSet<string>(knownHashes ?? [], StringComparer.Ordinal);
        Add(seeds);
    }

    public IReadOnlyList<CandidateEvaluation> Population => _population;

    public IReadOnlyList<CandidateRequest> Propose(int maxCount)
    {
        var requests = new List<CandidateRequest>();
        while (requests.Count < maxCount && _population.Count > 0 && Child() is { } child)
        {
            requests.Add(new CandidateRequest(child, _main, OptimizationStage.Refinement));
        }

        return requests;
    }

    public void Report(IReadOnlyList<CandidateEvaluation> evaluations) => Add(evaluations);

    private void Add(IEnumerable<CandidateEvaluation> evaluations)
    {
        foreach (var evaluation in evaluations)
        {
            _known.Add(evaluation.ConfigHash);
            if (evaluation.Status == CandidateStatus.Evaluated && _population.All(p => p.Id != evaluation.Id))
            {
                _population.Add(evaluation);
            }
        }

        _population.Sort((a, b) => (a.Part == _main) != (b.Part == _main) ? (a.Part == _main ? -1 : 1)
            : b.Score != a.Score ? b.Score!.Value.CompareTo(a.Score!.Value)
            : a.Id.CompareTo(b.Id));
        if (_population.Count > PopulationSize)
        {
            _population.RemoveRange(PopulationSize, _population.Count - PopulationSize);
        }
    }

    private ParameterVector? Child()
    {
        for (var attempt = 0; attempt < AttemptsPerChild; attempt++)
        {
            var genes = Tournament().Vector.Indices.ToArray();
            if (_population.Count > 1 && _random.NextDouble() < 0.5)
            {
                var other = Tournament().Vector;
                for (var d = 0; d < genes.Length; d++)
                {
                    if (_random.Next(2) == 1)
                    {
                        genes[d] = other[d];
                    }
                }
            }

            var mutations = 1 + _random.Next(3);
            for (var m = 0; m < mutations; m++)
            {
                var d = _random.Next(genes.Length);
                var delta = (1 + _random.Next(2)) * (_random.Next(2) == 0 ? -1 : 1);
                genes[d] = Math.Clamp(genes[d] + delta, 0, _space.Dimensions[d].Count - 1);
            }

            var child = new ParameterVector(genes);
            if (_known.Add(_space.ConfigHash(child)))
            {
                return child;
            }
        }

        return null; // nothing new around the population any more
    }

    /// <summary>The better of two random members (the population is sorted best first).</summary>
    private CandidateEvaluation Tournament() => _population[Math.Min(_random.Next(_population.Count), _random.Next(_population.Count))];
}

/// <summary>
/// The default search of PLAN §5: a latin hypercube sample of ~40 % of the budget plus the template itself, sieved by
/// successive halving, then evolutionary refinement from the survivors until the runner's budget is used up.
/// </summary>
public sealed class DefaultOptimizationStrategy : IOptimizationStrategy
{
    public const decimal SampleShare = 0.4m;

    private readonly ParameterSpace _space;
    private readonly DeterministicRandom _random;
    private readonly PeriodPart _main;
    private readonly SuccessiveHalvingStrategy _halving;
    private readonly List<CandidateEvaluation> _evaluations = [];
    private EvolutionaryStrategy? _evolution;

    /// <param name="main">The optimization part (<see cref="WalkForwardPlan.Main"/>), null = the whole period.</param>
    public DefaultOptimizationStrategy(ParameterSpace space, int budget, ulong seed, PeriodPart? main = null)
    {
        _space = space;
        _random = new DeterministicRandom(seed);
        _main = main ?? PeriodPart.Whole;
        var sample = LatinHypercube.Sample(space, Math.Max(6, (int)Math.Round(budget * SampleShare)), _random);
        _halving = new SuccessiveHalvingStrategy(sample.Prepend(space.Default), _main);
    }

    public IReadOnlyList<CandidateRequest> Propose(int maxCount)
    {
        if (!_halving.IsFinished)
        {
            return _halving.Propose(maxCount);
        }

        _evolution ??= new EvolutionaryStrategy(_space, _random, _evaluations, _evaluations.Select(e => e.ConfigHash), _main);
        return _evolution.Propose(maxCount);
    }

    public void Report(IReadOnlyList<CandidateEvaluation> evaluations)
    {
        _evaluations.AddRange(evaluations);
        if (_evolution != null)
        {
            _evolution.Report(evaluations);
        }
        else
        {
            _halving.Report(evaluations);
        }
    }
}
