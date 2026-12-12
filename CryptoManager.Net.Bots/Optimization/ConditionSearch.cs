using System.Globalization;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Gates;
using CryptoManager.Net.Bots.Parameters;

namespace CryptoManager.Net.Bots.Optimization;

/// <summary>
/// One indicator condition of a template as search dimensions (I4, PLAN_Bot-Optimierer.md §3): the user fixes the
/// structure (kind, indicator, comparison, side, mode), the optimizer varies only numbers - on/off, interval
/// (<see cref="IndicatorCatalog.TimeframeChoices"/>), periods (<see cref="IndicatorDescriptor.PeriodChoices"/>) and the
/// threshold (<see cref="IndicatorDescriptor.ThresholdSearch"/>). The template's own values are always on the grid, so
/// the template stays a point of the space.
/// </summary>
/// <remarks>A cross with a second indicator of the same kind and periods (MACD line × signal, WT1 × WT2) varies both
/// periods together; with another second indicator (EMA 50 × EMA 200) only the first one's, never onto the second's.
/// Both always share the interval.</remarks>
public sealed class ConditionSlot
{
    private readonly IndicatorDescriptor _descriptor;
    private readonly IndicatorDescriptor? _otherDescriptor;
    private readonly bool _otherTied;

    private ConditionSlot(string path, string label, IndicatorGateSpec template, int? entryIndex)
    {
        Path = path;
        Label = label;
        Template = template;
        EntryIndex = entryIndex;
        var feature = template.RequiredFeatures[0].Current;
        _descriptor = IndicatorCatalog.Of(feature);
        var other = OtherOf(template);
        if (other != null)
        {
            _otherDescriptor = IndicatorCatalog.Of(other);
            _otherTied = other.Kind == feature.Kind && other.Periods.SequenceEqual(feature.Periods);
        }

        var dimensions = new List<SearchDimension>
        {
            new(Descriptor($"{path}.enabled", $"{label}: an/aus", ParameterKind.Boolean, null, true), [false, true])
        };

        var timeframes = IndicatorCatalog.TimeframeChoices.Append(feature.Timeframe).Distinct().OrderBy(t => t.Duration()).Cast<object>().ToList();
        dimensions.Add(new SearchDimension(Descriptor($"{path}.timeframe", $"{label}: Intervall", ParameterKind.Enum, null, feature.Timeframe), timeframes));
        TimeframeDimension = 1;

        // Never onto an untied second indicator of the same kind (it can't cross itself); the template's own always stays.
        var periods = _descriptor.PeriodChoices.Append(feature.Periods)
            .Where(p => p.Count == _descriptor.Parameters.Count
                        && (p.SequenceEqual(feature.Periods) || other == null || _otherTied || other.Kind != feature.Kind || !p.SequenceEqual(other.Periods)))
            .Select(PeriodText).Distinct().OrderBy(t => t, PeriodComparer.Instance).Cast<object>().ToList();
        if (_descriptor.Parameters.Count > 0 && periods.Count > 1)
        {
            PeriodDimension = dimensions.Count;
            dimensions.Add(new SearchDimension(Descriptor($"{path}.periods", $"{label}: Periode", ParameterKind.Enum, null, PeriodText(feature.Periods)), periods));
        }

        if (ValueOf(template) is { } value && _descriptor.ThresholdSearch is { } search)
        {
            ValueDimension = dimensions.Count;
            var values = search.Values().Append(value).Distinct().Order().Cast<object>().ToList();
            dimensions.Add(new SearchDimension(Descriptor($"{path}.value", $"{label}: Wert", ParameterKind.Decimal, null, value), values));
        }

        Dimensions = dimensions;
    }

    /// <summary>"entryGates[0]" or "averaging.condition".</summary>
    public string Path { get; }

    /// <summary>"Einstiegsbedingung 1" or "Nachkauf-Bedingung".</summary>
    public string Label { get; }

    public IndicatorGateSpec Template { get; }

    /// <summary>The template's entry gate index; null for the averaging condition.</summary>
    public int? EntryIndex { get; }

    /// <summary>On/off first, then interval, periods (if varied) and value (if varied).</summary>
    public IReadOnlyList<SearchDimension> Dimensions { get; }

    private int TimeframeDimension { get; }

    private int? PeriodDimension { get; }

    private int? ValueDimension { get; }

    /// <summary>The slots of a template: every entry condition that parses, then the averaging condition.</summary>
    public static IReadOnlyList<ConditionSlot> Of(DcaBotConfig template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var slots = new List<ConditionSlot>();
        for (var i = 0; i < template.EntryGates.Count; i++)
        {
            if (IndicatorGates.TryParse(template.EntryGates[i], out _) is { } spec)
            {
                slots.Add(new ConditionSlot($"entryGates[{i}]", $"Einstiegsbedingung {i + 1}", spec, i));
            }
        }

        if (template.Averaging.Condition is { } condition && IndicatorGates.TryParse(condition.Gate, out _) is { } averaging)
        {
            slots.Add(new ConditionSlot("averaging.condition", "Nachkauf-Bedingung", averaging, null));
        }

        return slots;
    }

    /// <summary>The condition chosen by this slot's grid indices; null = switched off.</summary>
    public IndicatorGateSpec? Build(ReadOnlySpan<int> indices)
    {
        if (!(bool)Dimensions[0].Values[indices[0]])
        {
            return null;
        }

        var timeframe = (FeatureTimeframe)Dimensions[TimeframeDimension].Values[indices[TimeframeDimension]];
        var periods = PeriodDimension is { } p ? ParsePeriods((string)Dimensions[p].Values[indices[p]]) : Template.RequiredFeatures[0].Periods;
        var value = ValueDimension is { } v ? (decimal)Dimensions[v].Values[indices[v]] : ValueOf(Template);
        return Build(timeframe, periods, value);
    }

    /// <summary>The grid indices of a condition built by this slot (null = off) - the template's values for fields
    /// without effect.</summary>
    public int[] IndicesOf(IndicatorGateSpec? spec)
    {
        var indices = new int[Dimensions.Count];
        var feature = (spec ?? Template).RequiredFeatures[0].Current;
        indices[0] = spec == null ? 0 : 1;
        indices[TimeframeDimension] = IndexOf(Dimensions[TimeframeDimension], spec == null ? Template.RequiredFeatures[0].Timeframe : feature.Timeframe);
        if (PeriodDimension is { } p)
        {
            indices[p] = IndexOf(Dimensions[p], PeriodText(spec == null ? Template.RequiredFeatures[0].Periods : feature.Periods));
        }

        if (ValueDimension is { } v)
        {
            indices[v] = IndexOf(Dimensions[v], ValueOf(spec ?? Template)!.Value);
        }

        return indices;
    }

    /// <summary>A condition of a configuration belongs to this slot: same kind, indicator, comparison and side.</summary>
    public bool Matches(IndicatorGateSpec spec) => (Template, spec) switch
    {
        (IndicatorThresholdSpec t, IndicatorThresholdSpec s) => t.Operator == s.Operator && SameIndicator(t.Feature, s.Feature),
        (PriceVsIndicatorSpec t, PriceVsIndicatorSpec s) => t.Position == s.Position && SameIndicator(t.Feature, s.Feature),
        (IndicatorCrossSpec t, IndicatorCrossSpec s) => t.Direction == s.Direction && t.ValidCandles == s.ValidCandles && SameIndicator(t.Feature, s.Feature)
                                                        && (t.Other == null) == (s.Other == null) && (t.Other == null || SameIndicator(t.Other, s.Other!)),
        _ => false
    };

    /// <summary>Every feature a condition of this slot can read anywhere on the grid (lags of a cross included) - the
    /// features an optimization job computes once.</summary>
    public IEnumerable<FeatureDefinition> FeatureUniverse()
    {
        var periods = PeriodDimension is { } p ? Dimensions[p].Values.Select(x => ParsePeriods((string)x)) : [Template.RequiredFeatures[0].Periods];
        foreach (var timeframe in Dimensions[TimeframeDimension].Values.Cast<FeatureTimeframe>())
        {
            foreach (var choice in periods)
            {
                foreach (var feature in Build(timeframe, choice, ValueOf(Template)).RequiredFeatures)
                {
                    yield return feature;
                }
            }
        }
    }

    private IndicatorGateSpec Build(FeatureTimeframe timeframe, IReadOnlyList<int> periods, decimal? value)
    {
        var feature = _descriptor.Create(periods, timeframe);
        return Template switch
        {
            IndicatorThresholdSpec threshold => threshold with { Feature = feature, Value = value ?? threshold.Value },
            PriceVsIndicatorSpec price => price with { Feature = feature },
            IndicatorCrossSpec cross => cross with
            {
                Feature = feature,
                Other = cross.Other is { } other ? _otherDescriptor!.Create(_otherTied ? periods : other.Periods, timeframe) : null,
                Value = cross.Other == null ? value ?? cross.Value : null
            },
            _ => throw new NotSupportedException($"Condition kind {Template.Kind}.")
        };
    }

    private static bool SameIndicator(FeatureDefinition a, FeatureDefinition b) => IndicatorCatalog.Of(a).Key == IndicatorCatalog.Of(b).Key;

    private static FeatureDefinition? OtherOf(IndicatorGateSpec spec) => (spec as IndicatorCrossSpec)?.Other;

    private static decimal? ValueOf(IndicatorGateSpec spec) => spec switch
    {
        IndicatorThresholdSpec threshold => threshold.Value,
        IndicatorCrossSpec { Other: null } cross => cross.Value,
        _ => null
    };

    private static int IndexOf(SearchDimension dimension, object value)
    {
        for (var i = 0; i < dimension.Count; i++)
        {
            if (dimension.Values[i].Equals(value))
            {
                return i;
            }
        }

        // A value between the grid's (only a threshold can be): the nearest.
        if (value is decimal d)
        {
            var best = 0;
            for (var i = 1; i < dimension.Count; i++)
            {
                if (Math.Abs((decimal)dimension.Values[i] - d) < Math.Abs((decimal)dimension.Values[best] - d))
                {
                    best = i;
                }
            }

            return best;
        }

        throw new ArgumentException($"{value} is not a value of '{dimension.Path}'.");
    }

    /// <summary>"14" or "12,26,9".</summary>
    private static string PeriodText(IReadOnlyList<int> periods) => string.Join(',', periods.Select(p => p.ToString(CultureInfo.InvariantCulture)));

    private static IReadOnlyList<int> ParsePeriods(string text) => text.Length == 0 ? [] : text.Split(',').Select(t => int.Parse(t, CultureInfo.InvariantCulture)).ToList();

    private static ParameterDescriptor Descriptor(string path, string displayName, ParameterKind kind, string? unit, object defaultValue)
        => new(path, displayName, kind, unit, null, null, null, defaultValue, FieldClass.Ladder, true,
            "Bedingung aus der Vorlage - der Optimierer variiert nur an/aus, Intervall, Periode und Wert.");

    /// <summary>Orders "7" &lt; "14" &lt; "21" and "5,35,5" &lt; "8,17,9" &lt; "12,26,9" numerically.</summary>
    private sealed class PeriodComparer : IComparer<string>
    {
        public static PeriodComparer Instance { get; } = new();

        public int Compare(string? x, string? y)
        {
            var a = ParsePeriods(x ?? string.Empty);
            var b = ParsePeriods(y ?? string.Empty);
            for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                if (a[i] != b[i])
                {
                    return a[i].CompareTo(b[i]);
                }
            }

            return a.Count.CompareTo(b.Count);
        }
    }
}
