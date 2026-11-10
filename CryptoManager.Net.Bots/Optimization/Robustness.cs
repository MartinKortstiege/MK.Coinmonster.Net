using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Optimization;

/// <summary>
/// The robustness checks of a job (O4, PLAN_Bot-Optimierer.md §6) - null in <see cref="OptimizationJob.Robustness"/>
/// = none (the search alone, as in O3).
/// </summary>
public sealed record RobustnessSettings
{
    /// <summary>Walk-forward, anchored (decided 27.10.2026): the search optimizes on sections 1..N−1, the finalists are
    /// checked on section N, which the search never saw - the ranking sorts by that test value.</summary>
    public bool WalkForward { get; init; } = true;

    /// <summary>N of the walk-forward - equal sections by candle count.</summary>
    public int Sections { get; init; } = 4;

    /// <summary>How many finalists should pass the checks (and form the ranking).</summary>
    public int Finalists { get; init; } = 10;

    /// <summary>The most candidates that get the checks: one that fails is replaced by the next distinct result of the
    /// search until <see cref="Finalists"/> passed (seen live in O4: all ten best were variants of one setting that
    /// got liquidated when started 20 days later).</summary>
    public int MaxCandidates { get; init; } = 50;

    /// <summary>Staggered starts per finalist (3–5): the optimization part started k/40 later, k = 1..n.</summary>
    public int StaggeredStarts { get; init; } = 4;

    /// <summary>Every neighbour of a finalist (± one grid step per parameter) - the stability score.</summary>
    public bool Neighbors { get; init; } = true;

    /// <summary>Denominator of the staggered starts' offsets: k/40 of the optimization part's length.</summary>
    public const int StartOffsetDenominator = 40;

    public void Validate()
    {
        if (WalkForward && Sections < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(Sections), "Walk-forward needs at least two sections.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Finalists);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxCandidates, Finalists);
        ArgumentOutOfRangeException.ThrowIfNegative(StaggeredStarts);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(StaggeredStarts, StartOffsetDenominator / 2);
    }

    /// <summary>"wf4/f10of50/s4/n" - part of the job's scoring version.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Label => $"{(WalkForward ? $"wf{Sections}" : "wf-")}/f{Finalists}of{MaxCandidates}/s{StaggeredStarts}/{(Neighbors ? "n" : "n-")}";
}

/// <summary>
/// The parts of the period a job evaluates on (O4, PLAN §6): over <see cref="CandleSeries"/> slices, never copied.
/// </summary>
/// <remarks>
/// <para>Without walk-forward the search optimizes on the whole period (<see cref="Main"/>); with it on sections
/// 1..N−1 only, and <see cref="Test"/> (section N) is evaluated for the finalists alone - so the test section never
/// flows into the search (tested on a constructed case).</para>
/// <para><see cref="Sections"/> are equal by candle count, gap-free and without overlap: section k is
/// [k/N, (k+1)/N), and two neighbours share their boundary index (<see cref="PeriodPart.Indices"/>).</para>
/// <para><see cref="Starts"/>: <see cref="Main"/> started k/40 of its length later (k = 1..n) - DCA depends on the
/// path, so the same settings started a few days later can end very differently.</para>
/// </remarks>
public sealed class WalkForwardPlan
{
    private WalkForwardPlan(PeriodPart main, IReadOnlyList<PeriodPart> sections, PeriodPart? test, IReadOnlyList<PeriodPart> starts)
    {
        Main = main;
        Sections = sections;
        Test = test;
        Starts = starts;
        Halving = [main.PrefixOf(1, 3), main.PrefixOf(2, 3), main];
    }

    /// <param name="settings">Null = no robustness checks: the whole period, as in O3.</param>
    public static WalkForwardPlan For(RobustnessSettings? settings)
    {
        if (settings == null)
        {
            return new WalkForwardPlan(PeriodPart.Whole, [], null, []);
        }

        settings.Validate();
        var n = settings.Sections;
        var main = settings.WalkForward ? new PeriodPart(n - 1, n) : PeriodPart.Whole;
        IReadOnlyList<PeriodPart> sections = settings.WalkForward ? Enumerable.Range(0, n).Select(k => PeriodPart.Range(k, k + 1, n)).ToList() : [];
        var d = RobustnessSettings.StartOffsetDenominator;
        var starts = Enumerable.Range(1, settings.StaggeredStarts)
            .Select(k => PeriodPart.Range(main.End * k, main.End * d, main.Denominator * d))
            .ToList();
        return new WalkForwardPlan(main, sections, settings.WalkForward ? sections[^1] : null, starts);
    }

    /// <summary>What the search optimizes on: the whole period, or sections 1..N−1 with walk-forward.</summary>
    public PeriodPart Main { get; }

    /// <summary>Successive halving's parts: ⅓, ⅔ and all of <see cref="Main"/> - with walk-forward of 4 exactly the
    /// first one, two and three sections.</summary>
    public IReadOnlyList<PeriodPart> Halving { get; }

    /// <summary>All N sections (the last is <see cref="Test"/>); empty without walk-forward.</summary>
    public IReadOnlyList<PeriodPart> Sections { get; }

    /// <summary>The test section; null without walk-forward.</summary>
    public PeriodPart? Test { get; }

    public IReadOnlyList<PeriodPart> Starts { get; }

    /// <summary>Every part a job with this plan may evaluate on, each once - for the market features per part.</summary>
    public IReadOnlyList<PeriodPart> Parts => Halving.Concat(Sections).Concat(Starts).Distinct().ToList();
}

/// <summary>
/// The stability score of PLAN §6 ("Spitzen, die nur mit genau einem Wert funktionieren, fallen zurück"):
/// <code>
/// S = ½ · s₀ + ½ · (1/m) · Σᵢ min(vᵢ, s₀)
/// s₀ = the candidate's worst score over its own start and the staggered starts
/// vᵢ = the score of neighbour i (± one grid step in one parameter) on the same part,
///      or −|s₀| − 1 if the neighbour is excluded (liquidated, beyond a limit, too few cycles)
/// m  = number of distinct neighbour configurations that ran (invalid ones don't count); m = 0 → S = s₀
/// </code>
/// A neighbour never lifts the score (min) - a plateau keeps s₀, a peak between bad neighbours loses up to half of it,
/// and an excluded neighbour counts as the mirrored score, one point lower (also for s₀ = 0).
/// </summary>
public static class RobustScore
{
    /// <summary>Part of the job's scoring version - raise when the formula changes.</summary>
    public const string Version = "r1";

    public static decimal ExcludedNeighborValue(decimal own) => -Math.Abs(own) - 1;

    /// <summary>(1/m) · Σ min(vᵢ, s₀); null without neighbours.</summary>
    /// <param name="own">s₀.</param>
    /// <param name="neighbors">Each neighbour's score, null = excluded.</param>
    public static decimal? NeighborMean(decimal own, IReadOnlyCollection<decimal?> neighbors)
    {
        if (neighbors.Count == 0)
        {
            return null;
        }

        var sum = 0m;
        foreach (var neighbor in neighbors)
        {
            sum += Math.Min(neighbor ?? ExcludedNeighborValue(own), own);
        }

        return sum / neighbors.Count;
    }

    /// <summary>S.</summary>
    public static decimal Stable(decimal own, IReadOnlyCollection<decimal?> neighbors)
        => NeighborMean(own, neighbors) is { } mean ? own / 2 + mean / 2 : own;
}

/// <summary>A finalist's checks in figures (O4) - what the host stores with the candidate and exports.</summary>
/// <param name="Neighbors">Distinct neighbour configurations that ran.</param>
/// <param name="ExclusionReason">Null = ranked.</param>
public sealed record FinalistSummary(
    decimal? OptimizationScore,
    decimal? TestScore,
    decimal? WorstStartScore,
    decimal? NeighborScore,
    int Neighbors,
    string? ExclusionReason)
{
    /// <summary>DCA-19: its static twin, when it is dynamic.</summary>
    public StaticTwinSummary? Twin { get; init; }

    public static FinalistSummary Of(CandidateRobustness finalist)
        => new(finalist.OptimizationScore, finalist.TestScore, finalist.WorstStartScore, finalist.NeighborScore, finalist.Neighbors.Count, finalist.ExclusionReason)
        {
            Twin = finalist.Twin?.Summary
        };
}

/// <summary>
/// The static twin of a dynamic candidate (DCA-19): <see cref="DcaDynamics.ToStatic"/> of its configuration, run on the
/// same parts as the candidate - for a finalist its optimization part, walk-forward sections (the last is the test) and
/// staggered starts; for the template its optimization part and test section. Outside the budget, without neighbours.
/// </summary>
/// <param name="Main">On the optimization part.</param>
/// <param name="Test">On the walk-forward test section; null without walk-forward.</param>
public sealed record StaticTwin(
    CandidateEvaluation Main,
    IReadOnlyList<CandidateEvaluation> Sections,
    CandidateEvaluation? Test,
    IReadOnlyList<CandidateEvaluation> Starts)
{
    /// <summary>What the comparison uses: the test section with walk-forward (the "Prüfwert"), else the optimization part.</summary>
    public CandidateEvaluation Compared => Test ?? Main;

    /// <summary>s₀ like a finalist's: the lowest score of its own start and the staggered starts; null if one wasn't scored.</summary>
    public decimal? WorstStartScore
        => Starts.Prepend(Main).All(e => e.Status == CandidateStatus.Evaluated) ? Starts.Prepend(Main).Min(e => e.Score) : null;

    public StaticTwinSummary Summary => new(
        Compared.Status == CandidateStatus.Evaluated ? Compared.Score : null,
        WorstStartScore,
        Compared.Metrics?.NetProfitPct,
        Compared.Metrics?.MaxDrawdownPct,
        Compared.Status == CandidateStatus.Evaluated ? null : Compared.ExclusionReason ?? "nicht gerechnet",
        Main.ConfigHash);

    /// <summary>The twin's requests for a candidate (<paramref name="config"/> on <paramref name="main"/>, the optimization
    /// part): that part first, then <paramref name="parts"/> - all with the static configuration, exactly (not repaired on
    /// the grid).</summary>
    public static IReadOnlyList<CandidateRequest> Requests(DcaBotConfig config, PeriodPart main, IEnumerable<PeriodPart> parts, ParameterSpace space)
    {
        var twin = DcaDynamics.ToStatic(config);
        var vector = space.FromConfig(twin);
        return parts.Prepend(main).Select(part => new CandidateRequest(vector, part, OptimizationStage.StaticTwin) { Config = twin }).ToList();
    }

    /// <summary>The twin from the results of <see cref="Requests"/>, in their order.</summary>
    public static StaticTwin Of(IReadOnlyList<CandidateEvaluation> results, int sections, bool walkForward)
    {
        var sectionResults = results.Skip(1).Take(sections).ToList();
        return new StaticTwin(results[0], sectionResults, walkForward ? sectionResults[^1] : null, results.Skip(1 + sections).ToList());
    }
}

/// <summary>A static twin in figures (DCA-19) - stored with the dynamic candidate, shown as "Statisch" and
/// "Dynamik-Vorteil", exported as <c>cand.twin.*</c>.</summary>
/// <param name="Value">Its score where the comparison is made (<see cref="StaticTwin.Compared"/>); null when excluded there.</param>
/// <param name="NetProfitPct">Net profit there.</param>
/// <param name="MaxDrawdownPct">Drawdown there.</param>
/// <param name="ExclusionReason">Why it is excluded there; null when scored.</param>
/// <param name="ConfigHash">The twin's configuration (as run on the optimization part - from the cache it may be an equal
/// search candidate's) - "Vergleichen" finds it by that.</param>
public sealed record StaticTwinSummary(
    decimal? Value,
    decimal? WorstStartScore,
    decimal? NetProfitPct,
    decimal? MaxDrawdownPct,
    string? ExclusionReason,
    string ConfigHash);

/// <summary>A finalist with the results of its checks (O4) - one row of the robust ranking.</summary>
/// <param name="Main">Its evaluation on the optimization part (<see cref="WalkForwardPlan.Main"/>).</param>
/// <param name="Sections">Walk-forward: its evaluation on each single section (the last one is <paramref name="Test"/>).</param>
/// <param name="Starts">Its evaluations with the staggered starts.</param>
/// <param name="Neighbors">The evaluations of its distinct neighbours that ran (not the invalid ones).</param>
/// <param name="WorstStartScore">s₀: the lowest score of its own start and the staggered starts.</param>
/// <param name="NeighborScore">(1/m) · Σ min(vᵢ, s₀) - null without neighbours.</param>
/// <param name="OptimizationScore">"Optimierungswert": the stability score S (<see cref="RobustScore"/>).</param>
/// <param name="TestScore">"Prüfwert": its score on the test section (walk-forward).</param>
/// <param name="FinalScore">What the ranking sorts by: the test value with walk-forward, else the optimization value.</param>
/// <param name="ExclusionReason">Why it is out (German), e.g. "Abschnitt 2: liquidiert"; null = ranked.</param>
public sealed record CandidateRobustness(
    CandidateEvaluation Main,
    IReadOnlyList<CandidateEvaluation> Sections,
    CandidateEvaluation? Test,
    IReadOnlyList<CandidateEvaluation> Starts,
    IReadOnlyList<CandidateEvaluation> Neighbors,
    decimal? WorstStartScore,
    decimal? NeighborScore,
    decimal? OptimizationScore,
    decimal? TestScore,
    decimal? FinalScore,
    string? ExclusionReason)
{
    public bool IsRanked => ExclusionReason == null;

    /// <summary>DCA-19: its static twin when it is dynamic and ranked; null otherwise (or when the job was cancelled first).</summary>
    public StaticTwin? Twin { get; init; }

    /// <summary>
    /// The checks of one finalist put together (pure - tested with constructed evaluations):
    /// <list type="bullet">
    /// <item>Liquidated in any section, any staggered start or the test section → excluded.</item>
    /// <item>A staggered start or the test section beyond the job's limits (drawdown, cycles, …) → excluded too; the
    /// single sections 1..N−1 only count for a liquidation (a quarter alone may have few cycles).</item>
    /// <item>Otherwise s₀ = min(own score, start scores), S from the neighbours (<see cref="RobustScore"/>), and the
    /// final score is the test score (walk-forward) or S.</item>
    /// </list>
    /// </summary>
    public static CandidateRobustness Create(CandidateEvaluation main, IReadOnlyList<CandidateEvaluation> sections, CandidateEvaluation? test,
        IReadOnlyList<CandidateEvaluation> starts, IReadOnlyList<CandidateEvaluation> neighbors, bool walkForward)
    {
        ArgumentNullException.ThrowIfNull(main);
        if (main.Score is not { } own)
        {
            throw new ArgumentException("A finalist has a score on its optimization part.", nameof(main));
        }

        var ran = neighbors.Where(n => n.Status != CandidateStatus.Invalid).ToList();
        string? reason = null;
        for (var i = 0; i < sections.Count && reason == null; i++)
        {
            if (sections[i].Metrics?.Liquidated == true)
            {
                reason = $"Abschnitt {i + 1}: liquidiert";
            }
        }

        foreach (var start in starts)
        {
            if (reason == null && start.Status != CandidateStatus.Evaluated)
            {
                reason = $"Start {BotTime(start)}: {start.ExclusionReason ?? "nicht gerechnet"}";
            }
        }

        if (reason == null && walkForward && test is not { Status: CandidateStatus.Evaluated })
        {
            reason = $"Prüfabschnitt: {test?.ExclusionReason ?? "nicht gerechnet"}";
        }

        var worst = starts.Where(s => s.Score != null).Select(s => s.Score!.Value).Append(own).Min();
        var neighborScores = ran.Select(n => n.Score).ToList();
        var stable = RobustScore.Stable(worst, neighborScores);
        var testScore = test?.Status == CandidateStatus.Evaluated ? test.Score : null;
        decimal? final = reason != null ? null : walkForward ? testScore : stable;
        return new CandidateRobustness(main, sections, test, starts, ran, worst, RobustScore.NeighborMean(worst, neighborScores), stable, testScore, final,
            reason);

        static string BotTime(CandidateEvaluation evaluation) => evaluation.From.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The robust ranking: ranked finalists by final score (then optimization value, then id), the excluded
    /// ones after them in their search order.</summary>
    public static IReadOnlyList<CandidateRobustness> Order(IEnumerable<CandidateRobustness> finalists)
    {
        var list = finalists.ToList();
        return list.Where(f => f.IsRanked)
            .OrderByDescending(f => f.FinalScore)
            .ThenByDescending(f => f.OptimizationScore)
            .ThenBy(f => f.Main.Id)
            .Concat(list.Where(f => !f.IsRanked))
            .ToList();
    }
}
