namespace CryptoManager.Net.Bots.Optimization;

/// <summary>Which step of the search an evaluation belongs to (PLAN §5) - stored with it for the later analysis.</summary>
public enum OptimizationStage
{
    /// <summary>Successive halving, first third of the period.</summary>
    Screening,

    /// <summary>Successive halving, two thirds.</summary>
    Narrowing,

    /// <summary>Successive halving, the whole period.</summary>
    Final,

    /// <summary>Evolutionary refinement, the whole period.</summary>
    Refinement
}

/// <summary>One evaluation a strategy asks for: a candidate on a part of the period.</summary>
public sealed record CandidateRequest(ParameterVector Vector, PeriodPart Part, OptimizationStage Stage);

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
/// Successive halving (PLAN §5 "grob sieben"): all candidates on the first third of the period, the best third of them
/// on two thirds, the best third of those on the whole period - most candidates never cost a full run. Candidates that
/// are invalid or excluded drop out.
/// </summary>
public sealed class SuccessiveHalvingStrategy : IOptimizationStrategy
{
    private static readonly (PeriodPart Part, OptimizationStage Stage)[] Steps =
        [(new PeriodPart(1, 3), OptimizationStage.Screening), (new PeriodPart(2, 3), OptimizationStage.Narrowing), (PeriodPart.Whole, OptimizationStage.Final)];

    private readonly List<CandidateEvaluation> _final = [];
    private List<ParameterVector> _candidates;
    private CandidateEvaluation?[] _results;
    private int _step;
    private int _proposed;
    private int _reported;

    public SuccessiveHalvingStrategy(IEnumerable<ParameterVector> candidates)
    {
        _candidates = candidates.ToList();
        _results = new CandidateEvaluation?[_candidates.Count];
    }

    /// <summary>The parts of the period it evaluates on: ⅓, ⅔, whole.</summary>
    public static IReadOnlyList<PeriodPart> Parts { get; } = Steps.Select(s => s.Part).ToList();

    public bool IsFinished => _step >= Steps.Length || _candidates.Count == 0;

    /// <summary>The whole-period evaluations of the survivors.</summary>
    public IReadOnlyList<CandidateEvaluation> Final => _final;

    public IReadOnlyList<CandidateRequest> Propose(int maxCount)
    {
        if (IsFinished || _proposed > _reported)
        {
            return [];
        }

        var count = Math.Min(maxCount, _candidates.Count - _proposed);
        var (part, stage) = Steps[_step];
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
        if (Steps[_step].Part.IsWhole)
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
/// grid steps. Always on the whole period; configurations already known are never proposed again.
/// </summary>
public sealed class EvolutionaryStrategy : IOptimizationStrategy
{
    public const int PopulationSize = 8;
    private const int AttemptsPerChild = 50;

    private readonly ParameterSpace _space;
    private readonly DeterministicRandom _random;
    private readonly List<CandidateEvaluation> _population = [];
    private readonly HashSet<string> _known;

    /// <param name="seeds">Evaluations to start from - whole-period ones rank before shortened ones.</param>
    /// <param name="knownHashes">Configurations evaluated before (not to be proposed again).</param>
    public EvolutionaryStrategy(ParameterSpace space, DeterministicRandom random, IEnumerable<CandidateEvaluation> seeds, IEnumerable<string>? knownHashes = null)
    {
        _space = space;
        _random = random;
        _known = new HashSet<string>(knownHashes ?? [], StringComparer.Ordinal);
        Add(seeds);
    }

    public IReadOnlyList<CandidateEvaluation> Population => _population;

    public IReadOnlyList<CandidateRequest> Propose(int maxCount)
    {
        var requests = new List<CandidateRequest>();
        while (requests.Count < maxCount && _population.Count > 0 && Child() is { } child)
        {
            requests.Add(new CandidateRequest(child, PeriodPart.Whole, OptimizationStage.Refinement));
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

        _population.Sort((a, b) => a.Part.IsWhole != b.Part.IsWhole ? (a.Part.IsWhole ? -1 : 1)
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
    private readonly SuccessiveHalvingStrategy _halving;
    private readonly List<CandidateEvaluation> _evaluations = [];
    private EvolutionaryStrategy? _evolution;

    public DefaultOptimizationStrategy(ParameterSpace space, int budget, ulong seed)
    {
        _space = space;
        _random = new DeterministicRandom(seed);
        var sample = LatinHypercube.Sample(space, Math.Max(6, (int)Math.Round(budget * SampleShare)), _random);
        _halving = new SuccessiveHalvingStrategy(sample.Prepend(space.Default));
    }

    public IReadOnlyList<CandidateRequest> Propose(int maxCount)
    {
        if (!_halving.IsFinished)
        {
            return _halving.Propose(maxCount);
        }

        _evolution ??= new EvolutionaryStrategy(_space, _random, _evaluations, _evaluations.Select(e => e.ConfigHash));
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
