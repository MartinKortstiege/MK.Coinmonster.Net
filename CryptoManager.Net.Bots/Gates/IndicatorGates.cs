using System.Text.Json;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;

namespace CryptoManager.Net.Bots.Gates;

public enum ComparisonOperator
{
    LessThan,
    LessOrEqual,
    GreaterThan,
    GreaterOrEqual
}

/// <summary>Where the price must be relative to an indicator - or (cross) which way an indicator crossed.</summary>
public enum Side
{
    Above,
    Below
}

/// <summary>
/// An entry condition on indicator features (I2, ARCHITEKTUR §9.5) - the typed form of an
/// <see cref="EntryGateDefinition"/> of one of the <see cref="IndicatorGates.Kinds"/>. Stored as
/// <c>{"kind":"IndicatorThreshold","feature":"rsi(14)@1h","operator":"lessThan","value":35}</c> etc.
/// </summary>
public abstract record IndicatorGateSpec
{
    public abstract string Kind { get; }

    /// <summary>What the gate reads from <see cref="Market.MarketContext.Features"/> (lagged values included) - the
    /// host computes exactly these.</summary>
    public abstract IReadOnlyList<FeatureDefinition> RequiredFeatures { get; }

    /// <summary>Stable German text, e.g. "rsi(14)@1h &lt; 35" - the gate's name in journal and statistics.</summary>
    public abstract string Text { get; }

    /// <summary>German errors beyond the name grammar (catalog ranges, combinations).</summary>
    public abstract IReadOnlyList<string> Check();

    public abstract IEntryGate CreateGate();

    public EntryGateDefinition ToDefinition() => new()
    {
        Kind = Kind,
        Settings = SettingsOf().ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value, DcaConfigSchema.SerializerOptions))
    };

    /// <summary>The settings in their canonical order (part of the config hash).</summary>
    protected abstract IEnumerable<KeyValuePair<string, object>> SettingsOf();

    protected static IReadOnlyList<string> CheckFeature(FeatureDefinition feature) => IndicatorCatalog.Check(feature);
}

/// <summary>"rsi(14)@1h &lt; 35": a feature against a fixed value.</summary>
public sealed record IndicatorThresholdSpec(FeatureDefinition Feature, ComparisonOperator Operator, decimal Value) : IndicatorGateSpec
{
    public const string KindName = "IndicatorThreshold";

    public override string Kind => KindName;

    public override IReadOnlyList<FeatureDefinition> RequiredFeatures => [Feature];

    public override string Text => $"{Feature.Name} {IndicatorGates.Symbol(Operator)} {DecimalText.Format(Value)}";

    public override IReadOnlyList<string> Check()
    {
        var errors = CheckFeature(Feature).ToList();
        var descriptor = IndicatorCatalog.Of(Feature);
        if ((descriptor.ThresholdMin is { } min && Value < min) || (descriptor.ThresholdMax is { } max && Value > max))
        {
            errors.Add($"{Text}: Der Wert muss bei {descriptor.DisplayName} zwischen {Bound(descriptor.ThresholdMin)} und {Bound(descriptor.ThresholdMax)} liegen.");
        }

        return errors;
    }

    public override IEntryGate CreateGate() => new IndicatorThresholdGate(this);

    protected override IEnumerable<KeyValuePair<string, object>> SettingsOf() =>
    [
        new("feature", Feature.Name),
        new("operator", IndicatorGates.Name(Operator)),
        new("value", Value)
    ];

    private static string Bound(decimal? bound) => bound is { } b ? DecimalText.Format(b) : "–";
}

/// <summary>"Kurs unter ema(200)@4h": the last close above/below a price-like feature.</summary>
public sealed record PriceVsIndicatorSpec(FeatureDefinition Feature, Side Position) : IndicatorGateSpec
{
    public const string KindName = "PriceVsIndicator";

    public override string Kind => KindName;

    public override IReadOnlyList<FeatureDefinition> RequiredFeatures => [Feature];

    public override string Text => $"Kurs {(Position == Side.Above ? "über" : "unter")} {Feature.Name}";

    public override IReadOnlyList<string> Check()
    {
        var errors = CheckFeature(Feature).ToList();
        if (!Feature.IsPriceLike)
        {
            errors.Add($"{Text}: Der Kurs lässt sich nur mit Kurs, EMA, DEMA oder VWAP vergleichen.");
        }

        return errors;
    }

    public override IEntryGate CreateGate() => new PriceVsIndicatorGate(this);

    protected override IEnumerable<KeyValuePair<string, object>> SettingsOf() =>
    [
        new("feature", Feature.Name),
        new("position", Position == Side.Above ? "above" : "below")
    ];
}

/// <summary>
/// "macd(12,26,9).line@1h kreuzt über macd(12,26,9).signal@1h": the feature crossed the other one (or a value) within the
/// last <paramref name="ValidCandles"/> candles of its interval and is still on that side.
/// </summary>
/// <param name="Other">The second feature (same interval); null when crossing <paramref name="Value"/>.</param>
public sealed record IndicatorCrossSpec(FeatureDefinition Feature, Side Direction, FeatureDefinition? Other, decimal? Value, int ValidCandles) : IndicatorGateSpec
{
    public const string KindName = "IndicatorCross";
    public const int MaxValidCandles = 50;

    public override string Kind => KindName;

    /// <summary>Both sides at lags 0 … <see cref="ValidCandles"/> (a cross between lag j+1 and j).</summary>
    public override IReadOnlyList<FeatureDefinition> RequiredFeatures
        => Enumerable.Range(0, Math.Clamp(ValidCandles, 1, MaxValidCandles) + 1)
            .SelectMany(lag => Other == null ? [Feature.WithLag(lag)] : new[] { Feature.WithLag(lag), Other.WithLag(lag) })
            .ToList();

    public override string Text
    {
        get
        {
            var target = Other?.Name ?? (Value is { } v ? DecimalText.Format(v) : "?");
            var window = ValidCandles == 1 ? "letzte Kerze" : $"{ValidCandles} Kerzen";
            return $"{Feature.Name} kreuzt {(Direction == Side.Above ? "über" : "unter")} {target} ({window})";
        }
    }

    public override IReadOnlyList<string> Check()
    {
        var errors = CheckFeature(Feature).ToList();
        if ((Other == null) == (Value == null))
        {
            errors.Add($"{Text}: Entweder ein zweiter Indikator oder ein Wert.");
        }

        if (Other != null)
        {
            errors.AddRange(CheckFeature(Other));
            if (Other.Timeframe != Feature.Timeframe)
            {
                errors.Add($"{Text}: Beide Indikatoren brauchen dasselbe Intervall.");
            }
            else if (Other.IsPriceLike != Feature.IsPriceLike || (!Feature.IsPriceLike && Other.Kind != Feature.Kind))
            {
                errors.Add($"{Text}: Die beiden Indikatoren haben nicht dieselbe Größenordnung.");
            }
            else if (Other.Equals(Feature))
            {
                errors.Add($"{Text}: Ein Indikator kann sich nicht selbst kreuzen.");
            }
        }

        if (ValidCandles < 1 || ValidCandles > MaxValidCandles)
        {
            errors.Add($"{Text}: Die Gültigkeit muss zwischen 1 und {MaxValidCandles} Kerzen liegen.");
        }

        return errors;
    }

    public override IEntryGate CreateGate() => new IndicatorCrossGate(this);

    protected override IEnumerable<KeyValuePair<string, object>> SettingsOf()
    {
        yield return new("feature", Feature.Name);
        yield return new("direction", Direction == Side.Above ? "above" : "below");
        if (Other != null)
        {
            yield return new("other", Other.Name);
        }

        if (Value is { } value)
        {
            yield return new("value", value);
        }

        yield return new("validCandles", ValidCandles);
    }
}

/// <summary>Parsing, checking and building the indicator entry conditions of a configuration (I2).</summary>
public static class IndicatorGates
{
    public const int MaxGates = 5;

    public static IReadOnlyList<string> Kinds { get; } = [IndicatorThresholdSpec.KindName, PriceVsIndicatorSpec.KindName, IndicatorCrossSpec.KindName];

    public static bool IsIndicatorGate(EntryGateDefinition definition) => Kinds.Contains(definition.Kind);

    /// <summary>The typed condition, or null with German errors.</summary>
    public static IndicatorGateSpec? TryParse(EntryGateDefinition definition, out IReadOnlyList<string> errors)
    {
        var list = new List<string>();
        errors = list;
        var settings = definition.Settings ?? [];
        IndicatorGateSpec? spec = null;
        switch (definition.Kind)
        {
            case IndicatorThresholdSpec.KindName:
            {
                var feature = Feature(settings, "feature", list);
                var op = String(settings, "operator", list) switch
                {
                    "lessThan" => ComparisonOperator.LessThan,
                    "lessOrEqual" => ComparisonOperator.LessOrEqual,
                    "greaterThan" => ComparisonOperator.GreaterThan,
                    "greaterOrEqual" => ComparisonOperator.GreaterOrEqual,
                    var other => Invalid<ComparisonOperator>(list, $"Unbekannter Vergleich „{other}“.")
                };
                var value = Decimal(settings, "value", list, required: true);
                if (feature != null && value != null && list.Count == 0)
                {
                    spec = new IndicatorThresholdSpec(feature, op, value.Value);
                }

                Unexpected(settings, list, "feature", "operator", "value");
                break;
            }
            case PriceVsIndicatorSpec.KindName:
            {
                var feature = Feature(settings, "feature", list);
                var position = SideOf(String(settings, "position", list), list);
                if (feature != null && list.Count == 0)
                {
                    spec = new PriceVsIndicatorSpec(feature, position);
                }

                Unexpected(settings, list, "feature", "position");
                break;
            }
            case IndicatorCrossSpec.KindName:
            {
                var feature = Feature(settings, "feature", list);
                var direction = SideOf(String(settings, "direction", list), list);
                var other = settings.ContainsKey("other") ? Feature(settings, "other", list) : null;
                var value = Decimal(settings, "value", list, required: false);
                var valid = Integer(settings, "validCandles", list);
                if (feature != null && valid != null && list.Count == 0)
                {
                    spec = new IndicatorCrossSpec(feature, direction, other, value, valid.Value);
                }

                Unexpected(settings, list, "feature", "direction", "other", "value", "validCandles");
                break;
            }
            default:
                list.Add($"Unbekannter Gate-Typ „{definition.Kind}“.");
                break;
        }

        if (spec != null)
        {
            list.AddRange(spec.Check());
        }

        return list.Count == 0 ? spec : null;
    }

    /// <summary>The features a configuration's conditions need - entry conditions (I2), the averaging condition (I3) and
    /// the conditions of acting dynamics blocks (<see cref="DynamicsFeatures"/>) - what the host has to compute. A
    /// switched-off block needs nothing (its features would otherwise enter the run key).</summary>
    public static IReadOnlyList<FeatureDefinition> RequiredFeatures(DcaBotConfig config)
        => WithLevels(Features(config.EntryGates
            .Concat(config.Averaging.Condition is { } condition ? [condition.Gate] : [])
            .Concat(DynamicsConditions(config))), config);

    /// <summary>The features of the acting dynamics blocks - the impulse's (DCA-17) and the reversal's (DCA-18) conditions
    /// and the levels of the level TP (DCA-21). The optimizer doesn't search the conditions (yet), but its candidates read
    /// them, so a job computes them too.</summary>
    public static IReadOnlyList<FeatureDefinition> DynamicsFeatures(DcaBotConfig config) => WithLevels(Features(DynamicsConditions(config)), config);

    private static IReadOnlyList<FeatureDefinition> WithLevels(IReadOnlyList<FeatureDefinition> features, DcaBotConfig config)
    {
        var levels = new List<FeatureDefinition>();
        if (DcaDynamics.LevelTakeProfit(config) is { } levelTp)
        {
            levels.AddRange(LevelModel.Features(levelTp.Families, levelTp.SwingPct));
        }

        if (DcaDynamics.LevelStopLoss(config) is { } levelSl)
        {
            levels.AddRange(LevelModel.Features(levelSl.Families, levelSl.SwingPct));
        }

        if (DcaDynamics.LevelRetest(config) is { } retest)
        {
            levels.AddRange(LevelModel.Features(retest.Families, retest.SwingPct));
        }

        return levels.Count == 0 ? features : features.Concat(levels).Distinct().OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<EntryGateDefinition> DynamicsConditions(DcaBotConfig config)
        => (DcaDynamics.ImpulseTrailing(config)?.Condition is { } impulse ? [impulse] : Array.Empty<EntryGateDefinition>())
            .Concat(DcaDynamics.Reentry(config)?.ReversalCondition is { } reversal ? [reversal] : []);

    private static IReadOnlyList<FeatureDefinition> Features(IEnumerable<EntryGateDefinition> gates)
        => gates
            .Where(IsIndicatorGate)
            .Select(g => TryParse(g, out _))
            .OfType<IndicatorGateSpec>()
            .SelectMany(s => s.RequiredFeatures)
            .Distinct()
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>The configuration with its indicator conditions in canonical form (key order, number format), so two
    /// spellings of the same condition give the same config hash; unknown kinds stay as they are.</summary>
    public static DcaBotConfig Normalize(DcaBotConfig config)
    {
        if (config.EntryGates.Count > 0)
        {
            config = config with { EntryGates = config.EntryGates.Select(Canonical).ToList() };
        }

        if (config.Averaging.Condition is { } averaging)
        {
            config = config with { Averaging = config.Averaging with { Condition = averaging with { Gate = Canonical(averaging.Gate) } } };
        }

        if (config.Dynamics is { ImpulseTrailing.Condition: { } impulse } dynamics)
        {
            config = config with { Dynamics = dynamics with { ImpulseTrailing = dynamics.ImpulseTrailing with { Condition = Canonical(impulse) } } };
        }

        if (config.Dynamics is { Reentry.ReversalCondition: { } reversal } withReentry)
        {
            config = config with { Dynamics = withReentry with { Reentry = withReentry.Reentry with { ReversalCondition = Canonical(reversal) } } };
        }

        return config;

        static EntryGateDefinition Canonical(EntryGateDefinition gate) => IsIndicatorGate(gate) && TryParse(gate, out _) is { } spec ? spec.ToDefinition() : gate;
    }

    public static string Symbol(ComparisonOperator op) => op switch
    {
        ComparisonOperator.LessThan => "<",
        ComparisonOperator.LessOrEqual => "≤",
        ComparisonOperator.GreaterThan => ">",
        _ => "≥"
    };

    internal static string Name(ComparisonOperator op) => op switch
    {
        ComparisonOperator.LessThan => "lessThan",
        ComparisonOperator.LessOrEqual => "lessOrEqual",
        ComparisonOperator.GreaterThan => "greaterThan",
        _ => "greaterOrEqual"
    };

    internal static bool Holds(double value, ComparisonOperator op, double threshold) => op switch
    {
        ComparisonOperator.LessThan => value < threshold,
        ComparisonOperator.LessOrEqual => value <= threshold,
        ComparisonOperator.GreaterThan => value > threshold,
        _ => value >= threshold
    };

    // ================================================================================== settings

    private static FeatureDefinition? Feature(Dictionary<string, JsonElement> settings, string key, List<string> errors)
    {
        var text = String(settings, key, errors);
        if (text == null)
        {
            return null;
        }

        if (!FeatureDefinition.TryParse(text, out var feature, out var error))
        {
            errors.Add(error);
            return null;
        }

        return feature;
    }

    private static string? String(Dictionary<string, JsonElement> settings, string key, List<string> errors)
    {
        if (settings.TryGetValue(key, out var element) && element.ValueKind == JsonValueKind.String)
        {
            return element.GetString();
        }

        errors.Add($"„{key}“ fehlt oder ist kein Text.");
        return null;
    }

    private static decimal? Decimal(Dictionary<string, JsonElement> settings, string key, List<string> errors, bool required)
    {
        if (!settings.TryGetValue(key, out var element))
        {
            if (required)
            {
                errors.Add($"„{key}“ fehlt.");
            }

            return null;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var value))
        {
            return value;
        }

        errors.Add($"„{key}“ ist keine Zahl.");
        return null;
    }

    private static int? Integer(Dictionary<string, JsonElement> settings, string key, List<string> errors)
    {
        if (settings.TryGetValue(key, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value))
        {
            return value;
        }

        errors.Add($"„{key}“ fehlt oder ist keine ganze Zahl.");
        return null;
    }

    private static Side SideOf(string? text, List<string> errors) => text switch
    {
        "above" => Side.Above,
        "below" => Side.Below,
        null => Side.Above,
        _ => Invalid<Side>(errors, $"Unbekannte Richtung „{text}“ (above/below).")
    };

    private static T Invalid<T>(List<string> errors, string message)
    {
        errors.Add(message);
        return default!;
    }

    private static void Unexpected(Dictionary<string, JsonElement> settings, List<string> errors, params string[] known)
    {
        foreach (var key in settings.Keys.Where(k => !known.Contains(k)))
        {
            errors.Add($"Unbekannte Einstellung „{key}“.");
        }
    }
}

// ====================================================================================== gates

/// <summary>Common part: reads features from the context; missing ones block ("nicht verfügbar") - no start without
/// data. Reasons never contain values (the engine journals a gate only when its reason changes).</summary>
internal abstract class IndicatorGate(string name) : IEntryGate
{
    public string Name { get; } = name;

    public int RequiredHistoryMinutes => 1;

    public abstract GateDecision Evaluate(GateContext context);

    protected bool TryRead(GateContext context, FeatureDefinition feature, out double value)
    {
        value = 0;
        return context.MarketContext?.Features is { } features && features.TryGetValue(feature.Name, out value) && double.IsFinite(value);
    }

    protected GateDecision NotAvailable() => GateDecision.Blocked(Name, $"{Name}: Indikator nicht verfügbar");

    protected GateDecision Result(bool holds) => holds ? GateDecision.Open(Name, $"{Name}: erfüllt") : GateDecision.Blocked(Name, $"{Name}: nicht erfüllt");
}

internal sealed class IndicatorThresholdGate(IndicatorThresholdSpec spec) : IndicatorGate(spec.Text)
{
    public override GateDecision Evaluate(GateContext context)
        => TryRead(context, spec.Feature, out var value) ? Result(IndicatorGates.Holds(value, spec.Operator, (double)spec.Value)) : NotAvailable();
}

internal sealed class PriceVsIndicatorGate(PriceVsIndicatorSpec spec) : IndicatorGate(spec.Text)
{
    /// <summary>The last 1m close against the feature known at that close.</summary>
    public override GateDecision Evaluate(GateContext context)
    {
        if (context.RecentCloses.Count == 0 || !TryRead(context, spec.Feature, out var level))
        {
            return NotAvailable();
        }

        var close = (double)context.RecentCloses[^1].Close;
        return Result(spec.Position == Side.Above ? close > level : close < level);
    }
}

internal sealed class IndicatorCrossGate(IndicatorCrossSpec spec) : IndicatorGate(spec.Text)
{
    /// <summary>Crossed (from ≤ to &gt; for "über", from ≥ to &lt; for "unter") between lag j+1 and j for some j below
    /// <see cref="IndicatorCrossSpec.ValidCandles"/>, and still on that side now (lag 0).</summary>
    public override GateDecision Evaluate(GateContext context)
    {
        var count = spec.ValidCandles + 1;
        var difference = new double[count];
        for (var lag = 0; lag < count; lag++)
        {
            if (!TryRead(context, spec.Feature.WithLag(lag), out var a))
            {
                return NotAvailable();
            }

            double b;
            if (spec.Other is { } other)
            {
                if (!TryRead(context, other.WithLag(lag), out b))
                {
                    return NotAvailable();
                }
            }
            else
            {
                b = (double)spec.Value!.Value;
            }

            difference[lag] = spec.Direction == Side.Above ? a - b : b - a;
        }

        if (difference[0] <= 0)
        {
            return Result(false);
        }

        for (var j = 0; j < spec.ValidCandles; j++)
        {
            if (difference[j] > 0 && difference[j + 1] <= 0)
            {
                return Result(true);
            }
        }

        return Result(false);
    }
}
