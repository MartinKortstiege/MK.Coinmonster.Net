using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Parameters;

namespace CryptoManager.Net.Bots.Optimization;

/// <summary>
/// One building block of a template's dynamics as search dimensions (Y4, DCA-19): a block that acts in the template brings
/// "an/aus" plus its numbers - like an indicator condition (I4, <see cref="ConditionSlot"/>); a block that doesn't act
/// brings nothing. Its condition (impulse or reversal by indicator) stays as in the template, and the numbers it replaces
/// are not searched. Ranges: <see cref="DcaParameterCatalog.Dynamics"/>, <see cref="DcaParameterCatalog.ImpulseWindowChoices"/>
/// and <see cref="DcaParameterCatalog.ReentryMaxWaitChoices"/>; the template's own values are always on the grid.
/// </summary>
/// <remarks>Switched off, the block keeps the template's numbers (<c>enabled: false</c>) - two vectors that only differ in
/// the numbers of a switched-off block give the same configuration, so the runner computes it once.</remarks>
public sealed class DynamicsSlot
{
    private const string ImpulsePath = "dynamics.impulseTrailing";
    private const string ReentryPath = "dynamics.reentry";

    private readonly Func<DynamicsSettings, DynamicsSettings> _templateOn;
    private readonly Func<DynamicsSettings, DynamicsSettings> _templateOff;
    private readonly IReadOnlyList<Field> _fields;
    private readonly Func<DynamicsSettings, DynamicsSettings> _repair;

    private DynamicsSlot(DynamicsBlock block, string path, Func<DynamicsSettings, DynamicsSettings> templateOn, Func<DynamicsSettings, DynamicsSettings> templateOff,
        IReadOnlyList<Field> fields, Func<DynamicsSettings, DynamicsSettings>? repair = null)
    {
        Block = block;
        _templateOn = templateOn;
        _templateOff = templateOff;
        _fields = fields;
        _repair = repair ?? (d => d);
        Dimensions = [new SearchDimension(DcaParameterCatalog.Get($"{path}.enabled"), [false, true]), .. fields.Select(f => f.Dimension)];
    }

    public DynamicsBlock Block { get; }

    /// <summary>On/off first, then the block's numbers.</summary>
    public IReadOnlyList<SearchDimension> Dimensions { get; }

    /// <summary>The slots of a template: every block that acts in it, in panel order.</summary>
    public static IReadOnlyList<DynamicsSlot> Of(DcaBotConfig template)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (DcaDynamics.Effective(template).Dynamics is not { } dynamics)
        {
            return [];
        }

        var slots = new List<DynamicsSlot>();
        if (dynamics.ImpulseTrailing is { } impulse)
        {
            slots.Add(Impulse(impulse));
        }

        if (dynamics.Reentry is { } reentry)
        {
            slots.Add(Reentry(reentry));
        }

        return slots;
    }

    /// <summary>The block as this slot's grid indices choose it, on top of <paramref name="dynamics"/>.</summary>
    public DynamicsSettings Apply(DynamicsSettings dynamics, ReadOnlySpan<int> indices)
    {
        if (!(bool)Dimensions[0].Values[indices[0]])
        {
            return _templateOff(dynamics);
        }

        var result = _templateOn(dynamics);
        for (var i = 0; i < _fields.Count; i++)
        {
            result = _fields[i].Set(result, (decimal)_fields[i].Dimension.Values[indices[i + 1]]);
        }

        return _repair(result);
    }

    /// <summary>The grid indices of the block in <paramref name="dynamics"/> - off (and the template's numbers) when it
    /// doesn't act there.</summary>
    public int[] IndicesOf(DynamicsSettings? dynamics)
    {
        var on = dynamics is { Enabled: true } && Block.IsActive(dynamics);
        var source = on ? dynamics! : _templateOn(dynamics ?? new DynamicsSettings());
        var indices = new int[Dimensions.Count];
        indices[0] = on ? 1 : 0;
        for (var i = 0; i < _fields.Count; i++)
        {
            indices[i + 1] = Nearest(_fields[i].Dimension, _fields[i].Get(source));
        }

        return indices;
    }

    /// <summary>One dimension per searchable field of every block, for <see cref="EffectiveValues"/> (no grid values).</summary>
    public static IReadOnlyList<SearchDimension> ValueDimensions { get; } =
    [
        .. new[]
        {
            $"{ImpulsePath}.enabled", $"{ImpulsePath}.windowMinutes", $"{ImpulsePath}.risePct", $"{ImpulsePath}.deviationPct",
            $"{ReentryPath}.enabled", $"{ReentryPath}.pullbackPct", $"{ReentryPath}.reversalPct", $"{ReentryPath}.maxWaitMinutes"
        }.Select(path => new SearchDimension(DcaParameterCatalog.Get(path), []))
    ];

    /// <summary>
    /// What a configuration's dynamics do in every field the optimizer can search (<see cref="ValueDimensions"/>): whether a
    /// block acts, and its numbers - null where they have no effect (block off, a condition instead of the momentum or the
    /// percentage). An unlimited reentry wait is 0. For "Abweichung zur Vorlage" and the export.
    /// </summary>
    public static IReadOnlyList<ParameterValue> EffectiveValues(DcaBotConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var dynamics = DcaDynamics.Effective(config).Dynamics;
        var impulse = dynamics?.ImpulseTrailing;
        var momentum = impulse is { Condition: null };
        var reentry = dynamics?.Reentry;
        object?[] values =
        [
            impulse != null,
            momentum ? (decimal)impulse!.WindowMinutes : null,
            momentum ? impulse!.RisePct : null,
            impulse?.DeviationPct,
            reentry != null,
            reentry?.PullbackPct,
            reentry is { ReversalCondition: null } ? reentry.ReversalPct : null,
            reentry != null ? (decimal)(reentry.MaxWaitMinutes ?? 0) : null
        ];
        return ValueDimensions.Select((d, i) => new ParameterValue(d, values[i])).ToList();
    }

    // ================================================================================== blocks

    private static DynamicsSlot Impulse(ImpulseTrailingSettings template)
    {
        var fields = new List<Field>();
        if (template.Condition == null)
        {
            fields.Add(new Field(Dimension($"{ImpulsePath}.windowMinutes", DcaParameterCatalog.ImpulseWindowChoices.Select(m => (decimal)m), template.WindowMinutes),
                d => d.ImpulseTrailing!.WindowMinutes, (d, v) => d with { ImpulseTrailing = d.ImpulseTrailing! with { WindowMinutes = (int)v } }));
            // "Impuls vorbei unter" stays as set - only rises above it are valid (V01).
            fields.Add(new Field(Dimension($"{ImpulsePath}.risePct", null, template.RisePct, v => v > template.FadePct),
                d => d.ImpulseTrailing!.RisePct, (d, v) => d with { ImpulseTrailing = d.ImpulseTrailing! with { RisePct = v } }));
        }

        fields.Add(new Field(Dimension($"{ImpulsePath}.deviationPct", null, template.DeviationPct),
            d => d.ImpulseTrailing!.DeviationPct, (d, v) => d with { ImpulseTrailing = d.ImpulseTrailing! with { DeviationPct = v } }));

        return new DynamicsSlot(DcaDynamics.Blocks.Single(b => b.Key == DcaDynamics.ImpulseTrailingKey), ImpulsePath,
            d => d with { ImpulseTrailing = template with { Enabled = true } },
            d => d with { ImpulseTrailing = template with { Enabled = false } },
            fields);
    }

    private static DynamicsSlot Reentry(ReentrySettings template)
    {
        var fields = new List<Field>
        {
            new(Dimension($"{ReentryPath}.pullbackPct", null, template.PullbackPct),
                d => d.Reentry!.PullbackPct, (d, v) => d with { Reentry = d.Reentry! with { PullbackPct = v } })
        };

        Field? reversal = null;
        if (template.ReversalCondition == null)
        {
            reversal = new Field(Dimension($"{ReentryPath}.reversalPct", null, template.ReversalPct),
                d => d.Reentry!.ReversalPct, (d, v) => d with { Reentry = d.Reentry! with { ReversalPct = v } });
            fields.Add(reversal);
        }

        fields.Add(new Field(Dimension($"{ReentryPath}.maxWaitMinutes", DcaParameterCatalog.ReentryMaxWaitChoices.Select(m => (decimal)m), template.MaxWaitMinutes ?? 0),
            d => d.Reentry!.MaxWaitMinutes ?? 0, (d, v) => d with { Reentry = d.Reentry! with { MaxWaitMinutes = v == 0 ? null : (int)v } }));

        return new DynamicsSlot(DcaDynamics.Blocks.Single(b => b.Key == DcaDynamics.ReentryKey), ReentryPath,
            d => d with { Reentry = template with { Enabled = true } },
            d => d with { Reentry = template with { Enabled = false } },
            fields,
            d => reversal == null ? d : BelowPullback(d, reversal.Dimension));
    }

    /// <summary>The reversal has to stay below the pullback (V01): else the largest one on the grid below it.</summary>
    private static DynamicsSettings BelowPullback(DynamicsSettings dynamics, SearchDimension reversals)
    {
        var reentry = dynamics.Reentry!;
        if (reentry.ReversalPct < reentry.PullbackPct)
        {
            return dynamics;
        }

        var below = reversals.Values.Cast<decimal>().Where(v => v < reentry.PullbackPct).ToList();
        return below.Count == 0 ? dynamics : dynamics with { Reentry = reentry with { ReversalPct = below.Max() } };
    }

    /// <summary>The catalog's range (or <paramref name="choices"/>) plus the template's own value, ascending.</summary>
    private static SearchDimension Dimension(string path, IEnumerable<decimal>? choices, decimal templateValue, Func<decimal, bool>? valid = null)
    {
        var descriptor = DcaParameterCatalog.Get(path);
        var values = (choices ?? descriptor.Search!.Values()).Where(v => valid?.Invoke(v) ?? true).Append(templateValue).Distinct().Order().Cast<object>().ToList();
        return new SearchDimension(descriptor, values);
    }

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

    private sealed record Field(SearchDimension Dimension, Func<DynamicsSettings, decimal> Get, Func<DynamicsSettings, decimal, DynamicsSettings> Set);
}
