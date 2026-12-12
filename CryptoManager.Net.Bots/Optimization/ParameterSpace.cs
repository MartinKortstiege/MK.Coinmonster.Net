using System.Collections.Concurrent;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Parameters;

namespace CryptoManager.Net.Bots.Optimization;

/// <summary>One searched quantity: the grid of a number (<see cref="SearchRange"/>), the values of an enum, or
/// false/true - ascending/in declaration order.</summary>
public sealed record SearchDimension(ParameterDescriptor Descriptor, IReadOnlyList<object> Values)
{
    public string Path => Descriptor.Path;

    public int Count => Values.Count;
}

/// <summary>What a configuration has for a search dimension: a decimal (also for whole numbers), the enum value or the
/// bool - null when the field has no effect there (no averaging orders, regular take profit, stop loss off, …).</summary>
public sealed record ParameterValue(SearchDimension Dimension, object? Value);

/// <summary>A search dimension in which two configurations differ (e.g. a candidate and its template).</summary>
public sealed record ParameterChange(SearchDimension Dimension, object? From, object? To);

/// <summary>A candidate as one grid index per dimension of its <see cref="ParameterSpace"/> - value equality, so the
/// strategies can compare and the space can cache.</summary>
public sealed class ParameterVector : IEquatable<ParameterVector>
{
    private readonly int[] _indices;

    public ParameterVector(IEnumerable<int> indices)
    {
        _indices = indices.ToArray();
    }

    public IReadOnlyList<int> Indices => _indices;

    public int Length => _indices.Length;

    public int this[int dimension] => _indices[dimension];

    public ParameterVector With(int dimension, int index)
    {
        var copy = (int[])_indices.Clone();
        copy[dimension] = index;
        return new ParameterVector(copy);
    }

    public bool Equals(ParameterVector? other) => other != null && _indices.AsSpan().SequenceEqual(other._indices);

    public override bool Equals(object? obj) => Equals(obj as ParameterVector);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var index in _indices)
        {
            hash.Add(index);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => string.Join(',', _indices);
}

/// <summary>
/// The optimizer's search space over a template configuration (PLAN_Bot-Optimierer.md §3, O2): every optimizable field
/// with a search range (<see cref="ParameterDescriptor.Search"/>), optimizable enums/booleans, and the two derived
/// dimensions (<see cref="DcaParameterCatalog.DerivedSearch"/>). Everything else - pair, direction, leverage, margin
/// mode, initial margin, order types, references - stays as in the template.
/// </summary>
/// <remarks>
/// <para><see cref="ToConfig"/> turns grid indices into a configuration and keeps it valid: base + averaging margin =
/// the template's initial margin, the step follows from the coverage (§5.2, rounded to the 0.01 % input step), active
/// orders ≤ averaging orders, trailing deviation &lt; activation, with impulse trailing (DCA-17) switched on in the
/// candidate a regular take profit above the floor buffer. Fields without effect in the chosen mode are set to
/// their defaults (no averaging orders, multipliers with fewer than two, regular take profit, stop loss or pump/dump
/// protection off), so two vectors
/// that only differ there give the SAME configuration - and the runner computes it once.</para>
/// <para>Then the validator decides, and what it rejects is repaired on the grid: orders below the exchange minimum
/// (V02) or a ladder whose last order lies beyond the coverage limit → fewer averaging orders; isolated liquidation in
/// front of the last order (V04) → smaller coverage, then fewer orders; a stop loss behind the liquidation or in front
/// of averaging orders (V05) → the nearest stop loss on the grid without that, else no stop loss. What can't be
/// repaired (leverage above the symbol's maximum, …) stays invalid; the runner reports it without running it.</para>
/// </remarks>
public sealed class ParameterSpace
{
    private const int MaxRepairs = 200;

    private readonly DcaBotConfig _template;
    private readonly decimal _referencePrice;
    private readonly SymbolTradingRules _rules;
    private readonly DcaValidationContext _context;
    private readonly Dictionary<string, int> _dimensionIndex;
    private readonly ConcurrentDictionary<ParameterVector, DcaBotConfig> _configs = new();

    private ParameterSpace(DcaBotConfig template, decimal referencePrice, SymbolTradingRules rules, DcaValidationContext context,
        IReadOnlyList<ConditionSlot> conditions, IReadOnlyList<DynamicsSlot> dynamics)
    {
        _template = template;
        _referencePrice = referencePrice;
        _rules = rules;
        _context = context;
        Conditions = conditions;
        Dynamics = dynamics;
        Dimensions = SearchDimensions.Concat(conditions.SelectMany(c => c.Dimensions)).Concat(dynamics.SelectMany(d => d.Dimensions)).ToList();
        _dimensionIndex = Dimensions.Select((d, i) => (d.Path, i)).ToDictionary(x => x.Path, x => x.i, StringComparer.Ordinal);
    }

    /// <param name="referencePrice">The price the ladders are planned and validated at - the first open of the
    /// optimization period (also for its shortened stages, so a candidate stays the same configuration).</param>
    /// <param name="crossAccountEquity">Equity behind a cross position (the backtest's account equity), null = the
    /// initial margin.</param>
    /// <param name="indicatorsAvailable">The job feeds indicator features (I4) - without, the template's conditions are
    /// V01 errors and no candidate can run.</param>
    public static ParameterSpace Create(DcaBotConfig template, decimal referencePrice, SymbolTradingRules rules, decimal? crossAccountEquity = null,
        bool indicatorsAvailable = false)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(referencePrice, 0m);

        var context = DcaValidationContext.Default with
        {
            CrossAccountEquity = template.MarginMode == MarginMode.Cross ? crossAccountEquity : null,
            IndicatorsAvailable = indicatorsAvailable
        };
        return new ParameterSpace(template, referencePrice, rules, context, ConditionSlot.Of(template), DynamicsSlot.Of(template));
    }

    /// <summary>The dimensions every space has - they only depend on the catalog, in its order. A template's indicator
    /// conditions add theirs after them (I4, <see cref="Conditions"/>), then its dynamics blocks (Y4, <see cref="Dynamics"/>).</summary>
    public static IReadOnlyList<SearchDimension> SearchDimensions { get; } = CreateDimensions();

    /// <summary>All dimensions of a space over <paramref name="template"/>: <see cref="SearchDimensions"/>, then its
    /// conditions' (I4) and dynamics blocks' (Y4) - known without prices, e.g. to store with a job.</summary>
    public static IReadOnlyList<SearchDimension> DimensionsOf(DcaBotConfig template)
        => SearchDimensions.Concat(ConditionSlot.Of(template).SelectMany(c => c.Dimensions)).Concat(DynamicsSlot.Of(template).SelectMany(d => d.Dimensions)).ToList();

    /// <summary>Every indicator feature a candidate of a space over <paramref name="template"/> can read (I4): the job
    /// computes them once and shares them between all candidates. Empty without conditions. The conditions of dynamics
    /// blocks stay as in the template (Y4 searches their numbers, not the conditions) but count too - without them such a
    /// template's runs found no features.</summary>
    public static IReadOnlyList<Features.FeatureDefinition> FeatureUniverse(DcaBotConfig template)
        => ConditionSlot.Of(template).SelectMany(c => c.FeatureUniverse())
            .Concat(Gates.IndicatorGates.DynamicsFeatures(template))
            .Distinct().OrderBy(f => f.Name, StringComparer.Ordinal).ToList();

    public IReadOnlyList<SearchDimension> Dimensions { get; }

    /// <summary>I4: the template's indicator conditions whose numbers the space varies (dimensions after the
    /// catalog's).</summary>
    public IReadOnlyList<ConditionSlot> Conditions { get; }

    /// <summary>Y4 (DCA-19): the dynamics blocks that act in the template - on/off and their numbers (dimensions after the
    /// conditions'). Empty for a static template: then the space is exactly the one before Y4.</summary>
    public IReadOnlyList<DynamicsSlot> Dynamics { get; }

    private static IReadOnlyList<SearchDimension> CreateDimensions()
    {
        var dimensions = new List<SearchDimension>();
        foreach (var descriptor in DcaParameterCatalog.All)
        {
            if (descriptor.SearchVia is { } via)
            {
                if (dimensions.All(d => d.Path != via))
                {
                    dimensions.Add(Dimension(DcaParameterCatalog.DerivedSearch.Single(d => d.Path == via)));
                }

                continue;
            }

            if (!descriptor.Optimizable)
            {
                continue;
            }

            if (descriptor.Search != null || descriptor.Kind is ParameterKind.Enum or ParameterKind.Boolean)
            {
                dimensions.Add(Dimension(descriptor));
            }

            // Optimizable numbers without a range (the leverage): fixed by the user (PLAN §2).
        }

        return dimensions;
    }

    public DcaBotConfig Template => _template;

    /// <summary>The template's own values (nearest on the grid).</summary>
    public ParameterVector Default => FromConfig(_template);

    public int IndexOf(string path) => _dimensionIndex[path];

    /// <summary>The configuration of a vector - built and repaired once, then cached (thread-safe).</summary>
    public DcaBotConfig ToConfig(ParameterVector vector)
    {
        ArgumentNullException.ThrowIfNull(vector);
        if (vector.Length != Dimensions.Count)
        {
            throw new ArgumentException($"Vector of {vector.Length} for {Dimensions.Count} dimensions.", nameof(vector));
        }

        return _configs.GetOrAdd(vector, v => Repair(Choice.From(this, v)).Materialize(this));
    }

    public string ConfigHash(ParameterVector vector) => DcaConfigSchema.ComputeHash(ToConfig(vector));

    /// <summary>The validator's verdict on a vector's configuration at the space's reference price.</summary>
    public DcaEvaluation Validate(ParameterVector vector) => Validate(ToConfig(vector));

    /// <summary>The same verdict on any configuration - e.g. the exact template, which is not repaired.</summary>
    public DcaEvaluation Validate(DcaBotConfig config) => DcaConfigValidator.Evaluate(config, _referencePrice, _rules, _context);

    /// <summary>The grid indices nearest to a configuration - for a configuration made by <see cref="ToConfig"/>,
    /// <c>ToConfig(FromConfig(c))</c> is <c>c</c> again. Fields without effect map to their defaults' indices.</summary>
    public ParameterVector FromConfig(DcaBotConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var averaging = config.Averaging;
        var count = averaging.Count;
        var indices = new int[Dimensions.Count];
        for (var d = 0; d < Dimensions.Count; d++)
        {
            var dimension = Dimensions[d];
            indices[d] = dimension.Path switch
            {
                DcaParameterCatalog.BaseSharePath => Nearest(dimension, count > 0 && config.InitialMargin > 0
                    ? config.BaseOrder.Margin / config.InitialMargin * 100
                    : DefaultOf(dimension)),
                DcaParameterCatalog.CoveragePath => count > 0 ? CoverageIndex(dimension, averaging) : Nearest(dimension, DefaultOf(dimension)),
                "averaging.count" => Nearest(dimension, count),
                "averaging.stepMultiplier" => Nearest(dimension, count > 1 ? averaging.StepMultiplier : 1m),
                "averaging.amountMultiplier" => Nearest(dimension, count > 1 ? averaging.AmountMultiplier : 1m),
                "averaging.maxActive" => Nearest(dimension, averaging.MaxActive),
                "takeProfit.mode" => ValueIndex(dimension, config.TakeProfit.Mode),
                "takeProfit.pct" => Nearest(dimension, config.TakeProfit.Mode == TakeProfitMode.Regular ? config.TakeProfit.Pct : DefaultOf(dimension)),
                "takeProfit.trailingActivationPct" => Nearest(dimension, config.TakeProfit.TrailingActivationPct ?? DefaultOf(dimension)),
                "takeProfit.trailingDeviationPct" => Nearest(dimension, config.TakeProfit.TrailingDeviationPct ?? DefaultOf(dimension)),
                "stopLoss.enabled" => ValueIndex(dimension, config.StopLoss.Enabled),
                "stopLoss.pct" => Nearest(dimension, config.StopLoss.Enabled ? config.StopLoss.Pct : DefaultOf(dimension)),
                "risk.pumpDump.enabled" => ValueIndex(dimension, config.Risk.PumpDump.Enabled),
                "risk.pumpDump.windowMinutes" => Nearest(dimension, config.Risk.PumpDump.Enabled ? config.Risk.PumpDump.WindowMinutes : DefaultOf(dimension)),
                "risk.pumpDump.thresholdPct" => Nearest(dimension, config.Risk.PumpDump.Enabled ? config.Risk.PumpDump.ThresholdPct : DefaultOf(dimension)),
                "risk.pumpDump.cooldownMinutes" => Nearest(dimension, config.Risk.PumpDump.Enabled ? config.Risk.PumpDump.CooldownMinutes : DefaultOf(dimension)),
                "cycleCooldownSeconds" => Nearest(dimension, config.CycleCooldownSeconds),
                _ => -1 // a condition's (below)
            };
        }

        var offset = SearchDimensions.Count;
        foreach (var (slot, spec) in Conditions.Zip(ConditionsOf(config)))
        {
            slot.IndicesOf(spec).CopyTo(indices, offset);
            offset += slot.Dimensions.Count;
        }

        foreach (var slot in Dynamics)
        {
            slot.IndicesOf(config.Dynamics).CopyTo(indices, offset);
            offset += slot.Dimensions.Count;
        }

        return new ParameterVector(indices);
    }

    /// <summary>The template's dynamics with the vector's blocks (Y4); the template's own when it has none to search.</summary>
    private DynamicsSettings? DynamicsOf(ParameterVector vector)
    {
        var dynamics = _template.Dynamics;
        var offset = SearchDimensions.Count + Conditions.Sum(c => c.Dimensions.Count);
        foreach (var slot in Dynamics)
        {
            dynamics = slot.Apply(dynamics!, vector.Indices.Skip(offset).Take(slot.Dimensions.Count).ToArray());
            offset += slot.Dimensions.Count;
        }

        return dynamics;
    }

    /// <summary>The configuration's condition for each slot (null = off): its entry conditions are matched to the
    /// entry slots in order, by structure.</summary>
    private IEnumerable<Gates.IndicatorGateSpec?> ConditionsOf(DcaBotConfig config)
    {
        var entries = config.EntryGates.Select(g => Gates.IndicatorGates.TryParse(g, out _)).ToList();
        var next = 0;
        foreach (var slot in Conditions)
        {
            if (slot.EntryIndex == null)
            {
                yield return config.Averaging.Condition is { } condition && Gates.IndicatorGates.TryParse(condition.Gate, out _) is { } averaging
                                                                         && slot.Matches(averaging)
                    ? averaging
                    : null;
                continue;
            }

            if (next < entries.Count && entries[next] is { } spec && slot.Matches(spec))
            {
                next++;
                yield return spec;
            }
            else
            {
                yield return null;
            }
        }
    }

    /// <summary>The template's conditions with the vector's numbers (I4): entry conditions in their order, switched-off
    /// ones left out; an entry gate the space doesn't vary stays as it is.</summary>
    private DcaBotConfig WithConditions(DcaBotConfig config, ParameterVector vector)
    {
        if (Conditions.Count == 0)
        {
            return config;
        }

        var chosen = new Dictionary<ConditionSlot, Gates.IndicatorGateSpec?>();
        var offset = SearchDimensions.Count;
        foreach (var slot in Conditions)
        {
            chosen[slot] = slot.Build(vector.Indices.Skip(offset).Take(slot.Dimensions.Count).ToArray());
            offset += slot.Dimensions.Count;
        }

        var gates = new List<EntryGateDefinition>();
        for (var i = 0; i < _template.EntryGates.Count; i++)
        {
            if (Conditions.FirstOrDefault(c => c.EntryIndex == i) is not { } slot)
            {
                gates.Add(_template.EntryGates[i]);
            }
            else if (chosen[slot] is { } spec)
            {
                gates.Add(spec.ToDefinition());
            }
        }

        // Without averaging orders the averaging condition has no effect (and would be V01) - left out, like other fields
        // without effect.
        var averaging = config.Averaging.Count == 0
            ? null
            : Conditions.FirstOrDefault(c => c.EntryIndex == null) is { } averagingSlot
                ? chosen[averagingSlot] is { } condition ? _template.Averaging.Condition! with { Gate = condition.ToDefinition() } : null
                : config.Averaging.Condition;
        return config with { EntryGates = gates, Averaging = config.Averaging with { Condition = averaging } };
    }

    /// <summary>The readable conditions of a configuration - "Einstieg: rsi(14)@1h &lt; 35 · Nachkauf: …" (I4); empty
    /// without any.</summary>
    public static string ConditionsText(DcaBotConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var parts = new List<string>();
        var entries = config.EntryGates.Select(g => Gates.IndicatorGates.TryParse(g, out _)?.Text ?? g.Kind).ToList();
        if (entries.Count > 0)
        {
            parts.Add("Einstieg: " + string.Join(" + ", entries));
        }

        if (config.Averaging.Condition is { } condition)
        {
            parts.Add("Nachkauf: " + (Gates.IndicatorGates.TryParse(condition.Gate, out _)?.Text ?? condition.Gate.Kind));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    /// The configuration's actual value in every dimension - the derived ones computed back (base share = base order
    /// / initial margin, coverage of the ladder, both rounded to 0.01), null where the field has no effect. Unlike the
    /// vector this shows what a repair changed, and it works for any configuration (e.g. the template).
    /// </summary>
    public static IReadOnlyList<ParameterValue> EffectiveValues(DcaBotConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var averaging = config.Averaging;
        var orders = averaging.Count > 0;
        var takeProfit = config.TakeProfit;
        var trailing = takeProfit.Mode == TakeProfitMode.Trailing;
        var pumpDump = config.Risk.PumpDump;
        return SearchDimensions.Select(d => new ParameterValue(d, d.Path switch
        {
            DcaParameterCatalog.BaseSharePath => orders && config.InitialMargin > 0 ? Round2(config.BaseOrder.Margin / config.InitialMargin * 100) : null,
            DcaParameterCatalog.CoveragePath => orders ? Round2(DcaLadder.CoveragePct(averaging.StepPct, averaging.StepMultiplier, averaging.Count)) : null,
            "averaging.count" => (decimal)averaging.Count,
            "averaging.stepMultiplier" => averaging.Count > 1 ? averaging.StepMultiplier : null,
            "averaging.amountMultiplier" => averaging.Count > 1 ? averaging.AmountMultiplier : null,
            "averaging.maxActive" => orders ? (decimal)averaging.MaxActive : null,
            "takeProfit.mode" => takeProfit.Mode,
            "takeProfit.pct" => trailing ? null : takeProfit.Pct,
            "takeProfit.trailingActivationPct" => trailing ? takeProfit.TrailingActivationPct : null,
            "takeProfit.trailingDeviationPct" => trailing ? takeProfit.TrailingDeviationPct : null,
            "stopLoss.enabled" => config.StopLoss.Enabled,
            "stopLoss.pct" => config.StopLoss.Enabled ? config.StopLoss.Pct : null,
            "risk.pumpDump.enabled" => pumpDump.Enabled,
            "risk.pumpDump.windowMinutes" => pumpDump.Enabled ? (decimal)pumpDump.WindowMinutes : null,
            "risk.pumpDump.thresholdPct" => pumpDump.Enabled ? pumpDump.ThresholdPct : null,
            "risk.pumpDump.cooldownMinutes" => pumpDump.Enabled ? (decimal)pumpDump.CooldownMinutes : null,
            "cycleCooldownSeconds" => (decimal)config.CycleCooldownSeconds,
            _ => throw new InvalidOperationException($"No mapping for search dimension '{d.Path}'.")
        })).ToList();

        static object Round2(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>The dimensions in which <paramref name="to"/> differs from <paramref name="from"/>, in dimension order
    /// - "Abweichung zur Vorlage" of the ranking. Changed conditions (I4) come next, as text, then the dynamics blocks (Y4).</summary>
    public static IReadOnlyList<ParameterChange> Changes(DcaBotConfig from, DcaBotConfig to)
    {
        var changes = EffectiveValues(from).Zip(EffectiveValues(to))
            .Concat(DynamicsSlot.EffectiveValues(from).Zip(DynamicsSlot.EffectiveValues(to)))
            .Where(pair => !Equals(pair.First.Value, pair.Second.Value))
            .Select(pair => new ParameterChange(pair.First.Dimension, pair.First.Value, pair.Second.Value))
            .ToList();
        var dynamicsCount = changes.Count(c => c.Dimension.Path.StartsWith("dynamics.", StringComparison.Ordinal));
        var conditionsAt = changes.Count - dynamicsCount;
        var fromEntries = Texts(from.EntryGates);
        var toEntries = Texts(to.EntryGates);
        if (fromEntries != toEntries)
        {
            changes.Insert(conditionsAt++, new ParameterChange(EntryConditionsDimension, fromEntries, toEntries));
        }

        var fromAveraging = from.Averaging.Condition is { } a ? Texts([a.Gate]) : null;
        var toAveraging = to.Averaging.Condition is { } b ? Texts([b.Gate]) : null;
        if (fromAveraging != toAveraging)
        {
            changes.Insert(conditionsAt, new ParameterChange(AveragingConditionDimension, fromAveraging, toAveraging));
        }

        return changes;

        static string? Texts(IReadOnlyList<EntryGateDefinition> gates)
            => gates.Count == 0 ? null : string.Join(" + ", gates.Select(g => Gates.IndicatorGates.TryParse(g, out _)?.Text ?? g.Kind));
    }

    /// <summary>The entry conditions as one value of <see cref="Changes"/> (text; null = none).</summary>
    public static SearchDimension EntryConditionsDimension { get; } = new(new ParameterDescriptor("entryGates", "Einstiegsbedingungen", ParameterKind.Enum,
        null, null, null, null, null, FieldClass.Ladder, true, "Indikator-Bedingungen für den Zyklusstart (I2)."), []);

    /// <summary>The averaging condition as one value of <see cref="Changes"/> (text; null = none).</summary>
    public static SearchDimension AveragingConditionDimension { get; } = new(new ParameterDescriptor("averaging.condition", "Nachkauf-Bedingung", ParameterKind.Enum,
        null, null, null, null, null, FieldClass.Ladder, true, "Indikator-Bedingung für die Nachkäufe (I3)."), []);

    // ================================================================================== repair

    private Choice Repair(Choice choice)
    {
        for (var attempt = 0; attempt < MaxRepairs; attempt++)
        {
            var config = choice.Materialize(this);
            var averaging = config.Averaging;
            if (averaging.Count > 0 && DcaLadder.CoveragePct(averaging.StepPct, averaging.StepMultiplier, averaging.Count) >= DcaLadder.MaxCoveragePct)
            {
                // The 0.01 % step minimum can push a long, steep ladder beyond the limit (V01).
                choice = choice with { Count = choice.Count - 1 };
                continue;
            }

            var evaluation = DcaConfigValidator.Evaluate(config, _referencePrice, _rules, _context);
            var error = evaluation.Issues.FirstOrDefault(i => i.Severity == ValidationSeverity.Error);
            var stopLossWarning = config.StopLoss.Enabled ? evaluation.Issues.FirstOrDefault(i => i.Code == "V05") : null;
            var issue = error ?? stopLossWarning;
            if (issue == null)
            {
                return choice;
            }

            Choice? repaired = issue.Code switch
            {
                "V02" when choice.Count > 0 => choice with { Count = choice.Count - 1 },
                "V04" when choice.Count > 0 => choice.CoverageIndex > 0 ? choice with { CoverageIndex = choice.CoverageIndex - 1 } : choice with { Count = choice.Count - 1 },
                "V05" => OtherStopLoss(choice),
                _ => null
            };

            if (repaired == null)
            {
                return choice; // not repairable on the grid - stays invalid
            }

            choice = repaired;
        }

        return choice;
    }

    /// <summary>The stop loss on the grid nearest to the chosen one without a V05 issue, else no stop loss.</summary>
    private Choice OtherStopLoss(Choice choice)
    {
        var dimension = Dimensions[IndexOf("stopLoss.pct")];
        for (var distance = 1; distance < dimension.Count; distance++)
        {
            foreach (var index in new[] { choice.StopLossIndex + distance, choice.StopLossIndex - distance })
            {
                if (index < 0 || index >= dimension.Count)
                {
                    continue;
                }

                var candidate = choice with { StopLossIndex = index };
                var evaluation = DcaConfigValidator.Evaluate(candidate.Materialize(this), _referencePrice, _rules, _context);
                if (!evaluation.Issues.Any(i => i.Code == "V05"))
                {
                    return candidate;
                }
            }
        }

        return choice with { StopLossEnabled = false };
    }

    // ================================================================================== grid helpers

    private static SearchDimension Dimension(ParameterDescriptor descriptor) => descriptor.Kind switch
    {
        ParameterKind.Enum => new SearchDimension(descriptor, Enum.GetValues(descriptor.EnumType!).Cast<object>().ToList()),
        ParameterKind.Boolean => new SearchDimension(descriptor, [false, true]),
        _ => new SearchDimension(descriptor, descriptor.Search!.Values().Cast<object>().ToList())
    };

    private decimal Number(ParameterVector vector, string path) => (decimal)Dimensions[_dimensionIndex[path]].Values[vector[_dimensionIndex[path]]];

    private object Value(ParameterVector vector, string path) => Dimensions[_dimensionIndex[path]].Values[vector[_dimensionIndex[path]]];

    private decimal NumberAt(string path, int index) => (decimal)Dimensions[_dimensionIndex[path]].Values[index];

    private static decimal DefaultOf(SearchDimension dimension) => dimension.Descriptor.DefaultValue is decimal value ? value : 0m;

    private static int Nearest(SearchDimension dimension, decimal value)
    {
        var best = 0;
        for (var i = 1; i < dimension.Count; i++)
        {
            if (Math.Abs((decimal)dimension.Values[i] - value) < Math.Abs((decimal)dimension.Values[best] - value))
            {
                best = i;
            }
        }

        return best;
    }

    private static int ValueIndex(SearchDimension dimension, object value)
    {
        for (var i = 0; i < dimension.Count; i++)
        {
            if (dimension.Values[i].Equals(value))
            {
                return i;
            }
        }

        throw new ArgumentException($"{value} is not a value of '{dimension.Path}'.");
    }

    /// <summary>The coverage on the grid that gives exactly this step (several can - then the nearest to the actual
    /// coverage), so the configuration survives the round trip although the step is rounded.</summary>
    private static int CoverageIndex(SearchDimension dimension, AveragingSettings averaging)
    {
        var actual = DcaLadder.CoveragePct(averaging.StepPct, averaging.StepMultiplier, averaging.Count);
        var best = 0;
        for (var i = 1; i < dimension.Count; i++)
        {
            var (stepError, coverageError) = Distance(i);
            var (bestStepError, bestCoverageError) = Distance(best);
            if (stepError < bestStepError || (stepError == bestStepError && coverageError < bestCoverageError))
            {
                best = i;
            }
        }

        return best;

        (decimal StepError, decimal CoverageError) Distance(int index)
        {
            var coverage = (decimal)dimension.Values[index];
            return (Math.Abs(StepFor(coverage, averaging.StepMultiplier, averaging.Count) - averaging.StepPct), Math.Abs(coverage - actual));
        }
    }

    /// <summary>s = C / Σ m^j (§5.2) on the catalog's 0.01 % input step, never below it (like the presets).</summary>
    private static decimal StepFor(decimal coveragePct, decimal stepMultiplier, int count)
        => Math.Max(0.01m, Math.Round(DcaLadder.StepForCoverage(coveragePct, stepMultiplier, count), 2, MidpointRounding.AwayFromZero));

    private static decimal DefaultValue(string path) => (decimal)DcaParameterCatalog.Get(path).DefaultValue!;

    /// <summary>The take profit itself, or the smallest one on the grid above the floor buffer (unchanged if none is).</summary>
    private decimal TakeProfitAbove(decimal pct, decimal floorBufferPct)
        => pct > floorBufferPct
            ? pct
            : Dimensions[IndexOf("takeProfit.pct")].Values.Cast<decimal>().FirstOrDefault(v => v > floorBufferPct, pct);

    /// <summary>What a vector chooses, after mapping the grid - the repair works on it, then it becomes the config.</summary>
    private sealed record Choice(
        int Count,
        decimal BaseSharePct,
        int CoverageIndex,
        decimal StepMultiplier,
        decimal AmountMultiplier,
        int MaxActive,
        TakeProfitMode TakeProfitMode,
        decimal TakeProfitPct,
        decimal TrailingActivationPct,
        decimal TrailingDeviationPct,
        bool StopLossEnabled,
        int StopLossIndex,
        bool PumpDumpEnabled,
        int PumpDumpWindowMinutes,
        decimal PumpDumpThresholdPct,
        int PumpDumpCooldownMinutes,
        int CycleCooldownSeconds)
    {
        /// <summary>The vector it came from - its conditions' part (I4) is applied as it is; the repair never touches it.</summary>
        public ParameterVector Vector { get; init; } = null!;

        public static Choice From(ParameterSpace space, ParameterVector v) => new(
            (int)space.Number(v, "averaging.count"),
            space.Number(v, DcaParameterCatalog.BaseSharePath),
            v[space.IndexOf(DcaParameterCatalog.CoveragePath)],
            space.Number(v, "averaging.stepMultiplier"),
            space.Number(v, "averaging.amountMultiplier"),
            (int)space.Number(v, "averaging.maxActive"),
            (TakeProfitMode)space.Value(v, "takeProfit.mode"),
            space.Number(v, "takeProfit.pct"),
            space.Number(v, "takeProfit.trailingActivationPct"),
            space.Number(v, "takeProfit.trailingDeviationPct"),
            (bool)space.Value(v, "stopLoss.enabled"),
            v[space.IndexOf("stopLoss.pct")],
            (bool)space.Value(v, "risk.pumpDump.enabled"),
            (int)space.Number(v, "risk.pumpDump.windowMinutes"),
            space.Number(v, "risk.pumpDump.thresholdPct"),
            (int)space.Number(v, "risk.pumpDump.cooldownMinutes"),
            (int)space.Number(v, "cycleCooldownSeconds")) { Vector = v };

        public DcaBotConfig Materialize(ParameterSpace space)
        {
            var template = space._template;
            var total = template.InitialMargin;
            var hasOrders = Count > 0;
            var baseMargin = hasOrders ? Math.Round(total * BaseSharePct / 100, 2, MidpointRounding.AwayFromZero) : total;
            // The multipliers only act from the second averaging order on (seen live in O3: with one MO, 50 variants
            // differing only there filled the ranking, and an amount multiplier > 2 drew a martingale penalty).
            var hasMultipliers = Count > 1;
            var stepMultiplier = hasMultipliers ? StepMultiplier : 1m;
            var averaging = template.Averaging with
            {
                Margin = total - baseMargin,
                Count = Count,
                StepPct = hasOrders ? StepFor(space.NumberAt(DcaParameterCatalog.CoveragePath, CoverageIndex), stepMultiplier, Count) : DefaultValue("averaging.stepPct"),
                StepMultiplier = stepMultiplier,
                AmountMultiplier = hasMultipliers ? AmountMultiplier : 1m,
                MaxActive = hasOrders ? Math.Min(MaxActive, Count) : 1
            };

            // DCA-17: impulse trailing needs the regular take profit above its floor buffer (V01) - a trailing vector
            // becomes the regular one with the same percentage, a percentage at or below the buffer the next one above.
            // Y4: only when the candidate has the block switched on.
            var dynamics = space.DynamicsOf(Vector);
            var impulse = dynamics is { Enabled: true, ImpulseTrailing: { Enabled: true } chosen } ? chosen : null;
            var takeProfit = TakeProfitMode == TakeProfitMode.Regular || impulse != null
                ? template.TakeProfit with
                {
                    Mode = TakeProfitMode.Regular,
                    Pct = impulse != null ? space.TakeProfitAbove(TakeProfitPct, impulse.FloorBufferPct) : TakeProfitPct,
                    TrailingActivationPct = null,
                    TrailingDeviationPct = null
                }
                : template.TakeProfit with
                {
                    Mode = TakeProfitMode.Trailing,
                    Pct = DefaultValue("takeProfit.pct"),
                    TrailingActivationPct = TrailingActivationPct,
                    TrailingDeviationPct = TrailingDeviationPct < TrailingActivationPct ? TrailingDeviationPct : LargestDeviationBelow(space, TrailingActivationPct)
                };

            var stopLoss = template.StopLoss with
            {
                Enabled = StopLossEnabled,
                Pct = StopLossEnabled ? space.NumberAt("stopLoss.pct", StopLossIndex) : DefaultValue("stopLoss.pct")
            };

            var pumpDump = PumpDumpEnabled
                ? new PumpDumpSettings { Enabled = true, WindowMinutes = PumpDumpWindowMinutes, ThresholdPct = PumpDumpThresholdPct, CooldownMinutes = PumpDumpCooldownMinutes }
                : new PumpDumpSettings
                {
                    Enabled = false,
                    WindowMinutes = (int)DefaultValue("risk.pumpDump.windowMinutes"),
                    ThresholdPct = DefaultValue("risk.pumpDump.thresholdPct"),
                    CooldownMinutes = (int)DefaultValue("risk.pumpDump.cooldownMinutes")
                };

            return space.WithConditions(template with
            {
                BaseOrder = template.BaseOrder with { Margin = baseMargin },
                Averaging = averaging,
                TakeProfit = takeProfit,
                StopLoss = stopLoss,
                Risk = template.Risk with { PumpDump = pumpDump },
                CycleCooldownSeconds = CycleCooldownSeconds,
                Dynamics = dynamics
            }, Vector);
        }

        private static decimal LargestDeviationBelow(ParameterSpace space, decimal activation)
            => space.Dimensions[space.IndexOf("takeProfit.trailingDeviationPct")].Values.Cast<decimal>().Last(d => d < activation);
    }
}
