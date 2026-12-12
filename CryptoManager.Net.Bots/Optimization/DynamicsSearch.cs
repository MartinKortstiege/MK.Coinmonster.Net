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
    private const string LevelTpPath = "dynamics.levelTakeProfit";
    private const string LevelSlPath = "dynamics.levelStopLoss";
    private const string RetestPath = "dynamics.levelRetest";

    private readonly Func<DynamicsSettings, DynamicsSettings> _templateOn;
    private readonly Func<DynamicsSettings, DynamicsSettings> _templateOff;
    private readonly IReadOnlyList<Field> _fields;
    private readonly IReadOnlyList<Toggle> _toggles;
    private readonly Func<DynamicsSettings, DynamicsSettings> _repair;

    private DynamicsSlot(DynamicsBlock block, string path, Func<DynamicsSettings, DynamicsSettings> templateOn, Func<DynamicsSettings, DynamicsSettings> templateOff,
        IReadOnlyList<Field> fields, Func<DynamicsSettings, DynamicsSettings>? repair = null, IReadOnlyList<Toggle>? toggles = null)
    {
        Block = block;
        _templateOn = templateOn;
        _templateOff = templateOff;
        _fields = fields;
        _toggles = toggles ?? [];
        _repair = repair ?? (d => d);
        Dimensions = [new SearchDimension(DcaParameterCatalog.Get($"{path}.enabled"), [false, true]), .. fields.Select(f => f.Dimension), .. _toggles.Select(t => t.Dimension)];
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

        if (dynamics.LevelTakeProfit is { } levelTp)
        {
            slots.Add(LevelTakeProfit(levelTp));
        }

        if (dynamics.LevelStopLoss is { } levelSl)
        {
            slots.Add(LevelStopLoss(levelSl));
        }

        if (dynamics.LevelRetest is { } retest)
        {
            slots.Add(LevelRetest(retest));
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

        for (var i = 0; i < _toggles.Count; i++)
        {
            result = _toggles[i].Set(result, _toggles[i].Dimension.Values[indices[1 + _fields.Count + i]]);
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

        for (var i = 0; i < _toggles.Count; i++)
        {
            var value = _toggles[i].Get(source);
            var values = _toggles[i].Dimension.Values;
            indices[1 + _fields.Count + i] = Math.Max(0, Enumerable.Range(0, values.Count).FirstOrDefault(v => Equals(values[v], value), -1));
        }

        return indices;
    }

    /// <summary>One dimension per searchable field of every block, for <see cref="EffectiveValues"/> (no grid values).</summary>
    public static IReadOnlyList<SearchDimension> ValueDimensions { get; } =
    [
        .. new[]
        {
            $"{ImpulsePath}.enabled", $"{ImpulsePath}.windowMinutes", $"{ImpulsePath}.risePct", $"{ImpulsePath}.deviationPct",
            $"{ReentryPath}.enabled", $"{ReentryPath}.pullbackPct", $"{ReentryPath}.reversalPct", $"{ReentryPath}.maxWaitMinutes",
            $"{LevelTpPath}.enabled", $"{LevelTpPath}.bufferPct", $"{LevelTpPath}.rrMin"
        }.Concat(Features.LevelModel.All.Select(DcaParameterCatalog.LevelFamilyPath))
        .Concat([$"{LevelSlPath}.enabled", $"{LevelSlPath}.bufferPct", $"{LevelSlPath}.maxPct", $"{LevelSlPath}.breakEven.triggerRr", $"{LevelSlPath}.breakEven.minGapPct",
            $"{LevelSlPath}.ladder", $"{LevelSlPath}.ladderMinPct",
            $"{RetestPath}.enabled", $"{RetestPath}.validCandles", $"{RetestPath}.tolerancePct", $"{RetestPath}.impulsePct"])
        .Select(path => new SearchDimension(DcaParameterCatalog.Get(path), []))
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
        var levelTp = dynamics?.LevelTakeProfit;
        var levelSl = dynamics?.LevelStopLoss;
        var breakEven = levelSl?.BreakEven is { Enabled: true } be ? be : null;
        var retest = dynamics?.LevelRetest;
        object?[] values =
        [
            impulse != null,
            momentum ? (decimal)impulse!.WindowMinutes : null,
            momentum ? impulse!.RisePct : null,
            impulse?.DeviationPct,
            reentry != null,
            reentry?.PullbackPct,
            reentry is { ReversalCondition: null } ? reentry.ReversalPct : null,
            reentry != null ? (decimal)(reentry.MaxWaitMinutes ?? 0) : null,
            levelTp != null,
            levelTp?.BufferPct,
            levelTp?.RrMin,
            .. Features.LevelModel.All.Select(f => levelTp != null ? (object)levelTp.Families.Contains(f) : null),
            levelSl != null,
            levelSl?.BufferPct,
            levelSl?.MaxPct,
            breakEven?.TriggerRr,
            breakEven?.MinGapPct,
            levelSl?.Ladder,
            levelSl is { Ladder: LevelLadder.ToLevel } ? levelSl.LadderMinPct : null,
            retest != null,
            retest != null ? (decimal)retest.ValidCandles : null,
            retest?.TolerancePct,
            retest?.ImpulsePct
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

    /// <summary>Y6: buffer and RR on their grids; each of the template's level families on or off (at least one stays on -
    /// otherwise the template's first). Families the template doesn't use are not tried.</summary>
    private static DynamicsSlot LevelTakeProfit(LevelTakeProfitSettings template)
    {
        var fields = new List<Field>
        {
            new(Dimension($"{LevelTpPath}.bufferPct", null, template.BufferPct),
                d => d.LevelTakeProfit!.BufferPct, (d, v) => d with { LevelTakeProfit = d.LevelTakeProfit! with { BufferPct = v } }),
            new(Dimension($"{LevelTpPath}.rrMin", null, template.RrMin),
                d => d.LevelTakeProfit!.RrMin, (d, v) => d with { LevelTakeProfit = d.LevelTakeProfit! with { RrMin = v } })
        };

        var families = template.Families.Distinct().ToList();
        var toggles = families.Count < 2
            ? []
            : families.Select(f => new Toggle(new SearchDimension(DcaParameterCatalog.Get(DcaParameterCatalog.LevelFamilyPath(f)), [false, true]),
                d => d.LevelTakeProfit!.Families.Contains(f),
                (d, on) => d with { LevelTakeProfit = d.LevelTakeProfit! with { Families = WithFamily(d.LevelTakeProfit.Families, f, (bool)on) } })).ToList();

        return new DynamicsSlot(DcaDynamics.Blocks.Single(b => b.Key == DcaDynamics.LevelTakeProfitKey), LevelTpPath,
            d => d with { LevelTakeProfit = template with { Enabled = true } },
            d => d with { LevelTakeProfit = template with { Enabled = false } },
            fields,
            d => d.LevelTakeProfit!.Families.Count > 0 ? d : d with { LevelTakeProfit = d.LevelTakeProfit with { Families = [families[0]] } },
            toggles);
    }

    /// <summary>Y7: buffer and maximum distance of the stop; with the break-even its trigger and minimum gap; Y8: the ladder
    /// (fixed or to the level).</summary>
    private static DynamicsSlot LevelStopLoss(LevelStopLossSettings template)
    {
        var fields = new List<Field>
        {
            new(Dimension($"{LevelSlPath}.bufferPct", null, template.BufferPct),
                d => d.LevelStopLoss!.BufferPct, (d, v) => d with { LevelStopLoss = d.LevelStopLoss! with { BufferPct = v } }),
            new(Dimension($"{LevelSlPath}.maxPct", null, template.MaxPct),
                d => d.LevelStopLoss!.MaxPct, (d, v) => d with { LevelStopLoss = d.LevelStopLoss! with { MaxPct = v } })
        };

        if (template.BreakEven.Enabled)
        {
            fields.Add(new Field(Dimension($"{LevelSlPath}.breakEven.triggerRr", null, template.BreakEven.TriggerRr),
                d => d.LevelStopLoss!.BreakEven.TriggerRr,
                (d, v) => d with { LevelStopLoss = d.LevelStopLoss! with { BreakEven = d.LevelStopLoss.BreakEven with { TriggerRr = v } } }));
            fields.Add(new Field(Dimension($"{LevelSlPath}.breakEven.minGapPct", null, template.BreakEven.MinGapPct),
                d => d.LevelStopLoss!.BreakEven.MinGapPct,
                (d, v) => d with { LevelStopLoss = d.LevelStopLoss! with { BreakEven = d.LevelStopLoss.BreakEven with { MinGapPct = v } } }));
        }

        Toggle[] ladder =
        [
            new(new SearchDimension(DcaParameterCatalog.Get($"{LevelSlPath}.ladder"), [LevelLadder.Fixed, LevelLadder.ToLevel]),
                d => d.LevelStopLoss!.Ladder, (d, v) => d with { LevelStopLoss = d.LevelStopLoss! with { Ladder = (LevelLadder)v } })
        ];
        // The minimum coverage only acts with the ladder to the level - with the fixed one it stays as in the template.
        if (template.Ladder == LevelLadder.ToLevel)
        {
            fields.Add(new Field(Dimension($"{LevelSlPath}.ladderMinPct", null, template.LadderMinPct),
                d => d.LevelStopLoss!.LadderMinPct, (d, v) => d with { LevelStopLoss = d.LevelStopLoss! with { LadderMinPct = v } }));
        }

        return new DynamicsSlot(DcaDynamics.Blocks.Single(b => b.Key == DcaDynamics.LevelStopLossKey), LevelSlPath,
            d => d with { LevelStopLoss = template with { Enabled = true } },
            d => d with { LevelStopLoss = template with { Enabled = false } },
            fields,
            d => d.LevelStopLoss is { Ladder: LevelLadder.Fixed } fixedLadder ? d with { LevelStopLoss = fixedLadder with { LadderMinPct = template.LadderMinPct } } : d,
            ladder);
    }

    /// <summary>Y9: the retest's window and tolerance; with an impulsive breakout in the template also its minimum move.</summary>
    private static DynamicsSlot LevelRetest(LevelRetestSettings template)
    {
        var fields = new List<Field>
        {
            new(Dimension($"{RetestPath}.validCandles", null, template.ValidCandles),
                d => d.LevelRetest!.ValidCandles, (d, v) => d with { LevelRetest = d.LevelRetest! with { ValidCandles = (int)v } }),
            new(Dimension($"{RetestPath}.tolerancePct", null, template.TolerancePct),
                d => d.LevelRetest!.TolerancePct, (d, v) => d with { LevelRetest = d.LevelRetest! with { TolerancePct = v } })
        };

        if (template.ImpulsePct is { } impulse)
        {
            fields.Add(new Field(Dimension($"{RetestPath}.impulsePct", null, impulse),
                d => d.LevelRetest!.ImpulsePct ?? impulse, (d, v) => d with { LevelRetest = d.LevelRetest! with { ImpulsePct = v } }));
        }

        return new DynamicsSlot(DcaDynamics.Blocks.Single(b => b.Key == DcaDynamics.LevelRetestKey), RetestPath,
            d => d with { LevelRetest = template with { Enabled = true } },
            d => d with { LevelRetest = template with { Enabled = false } },
            fields);
    }

    /// <summary>The families with <paramref name="family"/> on or off, in the panel's (enum) order.</summary>
    private static IReadOnlyList<Features.LevelFamily> WithFamily(IReadOnlyList<Features.LevelFamily> families, Features.LevelFamily family, bool on)
        => Features.LevelModel.All.Where(f => f == family ? on : families.Contains(f)).ToList();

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

    private sealed record Toggle(SearchDimension Dimension, Func<DynamicsSettings, object> Get, Func<DynamicsSettings, object, DynamicsSettings> Set);
}
