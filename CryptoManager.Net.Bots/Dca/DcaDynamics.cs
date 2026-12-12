namespace CryptoManager.Net.Bots.Dca;

/// <summary>A building block of <see cref="DynamicsSettings"/> (DCA-16) - how the rest of the code finds out whether it
/// acts, and how to leave it out.</summary>
/// <param name="Key">Stable key, e.g. "impulseTrailing" (export, stored variant).</param>
/// <param name="DisplayName">German name for panel, lists and the optimizer's ranking.</param>
/// <param name="IsActive">The block is configured AND switched on.</param>
/// <param name="Remove">The settings without this block (its sub-block null).</param>
public sealed record DynamicsBlock(string Key, string DisplayName, Func<DynamicsSettings, bool> IsActive, Func<DynamicsSettings, DynamicsSettings> Remove);

/// <summary>
/// Static and dynamic bot (DCA-16): what of a configuration's <see cref="DcaBotConfig.Dynamics"/> actually acts. Engine,
/// validator, backtest and optimizer work with <see cref="Effective"/>; a run key uses <see cref="RunHash"/>, so a
/// switched-off block gives the same run as no block at all. The stored configuration keeps switched-off blocks with
/// their settings - its <see cref="DcaConfigSchema.ComputeHash"/> includes them (decided 2026-10-28).
/// </summary>
public static class DcaDynamics
{
    public const string ImpulseTrailingKey = "impulseTrailing";

    public const string ReentryKey = "reentry";

    public const string LevelTakeProfitKey = "levelTakeProfit";

    public const string LevelStopLossKey = "levelStopLoss";

    public const string LevelRetestKey = "levelRetest";

    /// <summary>The known building blocks, in panel order. Each one registers here (Y2–Y9).</summary>
    public static IReadOnlyList<DynamicsBlock> Blocks { get; } =
    [
        new(ImpulseTrailingKey, "Impuls-Trailing am TP", d => d.ImpulseTrailing is { Enabled: true }, d => d with { ImpulseTrailing = null }),
        new(ReentryKey, "Wiedereinstieg nach Rücksetzer", d => d.Reentry is { Enabled: true }, d => d with { Reentry = null }),
        new(LevelTakeProfitKey, "TP am Level", d => d.LevelTakeProfit is { Enabled: true }, d => d with { LevelTakeProfit = null }),
        new(LevelStopLossKey, "SL am Level und Einstand", d => d.LevelStopLoss is { Enabled: true }, d => d with { LevelStopLoss = null }),
        new(LevelRetestKey, "Einstieg nach Level-Retest", d => d.LevelRetest is { Enabled: true }, d => d with { LevelRetest = null })
    ];

    /// <summary>"Statisch" or "Dynamisch: Impuls-Trailing am TP, …" - what lists and results show.</summary>
    public static string Describe(DcaBotConfig config)
        => ActiveBlocks(config) is { Count: > 0 } blocks ? "Dynamisch: " + string.Join(", ", blocks.Select(b => b.DisplayName)) : "Statisch";

    /// <summary>The impulse trailing as it acts; null when off.</summary>
    public static ImpulseTrailingSettings? ImpulseTrailing(DcaBotConfig config) => Effective(config).Dynamics?.ImpulseTrailing;

    /// <summary>The reentry after a pullback as it acts; null when off.</summary>
    public static ReentrySettings? Reentry(DcaBotConfig config) => Effective(config).Dynamics?.Reentry;

    /// <summary>The take profit at a level as it acts; null when off.</summary>
    public static LevelTakeProfitSettings? LevelTakeProfit(DcaBotConfig config) => Effective(config).Dynamics?.LevelTakeProfit;

    /// <summary>The stop loss at a level (with break-even) as it acts; null when off.</summary>
    public static LevelStopLossSettings? LevelStopLoss(DcaBotConfig config) => Effective(config).Dynamics?.LevelStopLoss;

    /// <summary>The start after a level retest as it acts; null when off.</summary>
    public static LevelRetestSettings? LevelRetest(DcaBotConfig config) => Effective(config).Dynamics?.LevelRetest;

    /// <summary>The configuration as it acts: switched-off blocks left out, no dynamics at all when the main switch is
    /// off or no block is active - then it is exactly the static configuration.</summary>
    public static DcaBotConfig Effective(DcaBotConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Dynamics is not { } dynamics)
        {
            return config;
        }

        if (!dynamics.Enabled)
        {
            return config with { Dynamics = null };
        }

        var effective = dynamics;
        var active = false;
        foreach (var block in Blocks)
        {
            if (block.IsActive(effective))
            {
                active = true;
            }
            else
            {
                effective = block.Remove(effective);
            }
        }

        return !active ? config with { Dynamics = null }
            : effective == dynamics ? config
            : config with { Dynamics = effective };
    }

    /// <summary>The static twin: main switch off, the blocks' settings kept (the optimizer's comparison, DCA-19).</summary>
    public static DcaBotConfig ToStatic(DcaBotConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.Dynamics is { Enabled: true } dynamics ? config with { Dynamics = dynamics with { Enabled = false } } : config;
    }

    /// <summary>At least one block acts.</summary>
    public static bool IsDynamic(DcaBotConfig config) => Effective(config).Dynamics != null;

    /// <summary>"static" or "dynamic" - the stored and exported variant of an optimizer candidate (DCA-19).</summary>
    public static string Variant(DcaBotConfig config) => IsDynamic(config) ? DynamicVariant : StaticVariant;

    public const string StaticVariant = "static";

    public const string DynamicVariant = "dynamic";

    /// <summary>The keys of the blocks that act, space-separated ("impulseTrailing reentry"); empty for a static configuration.</summary>
    public static string ActiveKeys(DcaBotConfig config) => string.Join(' ', ActiveBlocks(config).Select(b => b.Key));

    /// <summary>The blocks that act, in panel order; empty for a static configuration.</summary>
    public static IReadOnlyList<DynamicsBlock> ActiveBlocks(DcaBotConfig config)
        => Effective(config).Dynamics is { } dynamics ? Blocks.Where(b => b.IsActive(dynamics)).ToList() : [];

    /// <summary>The config hash of a <see cref="Backtesting.BacktestRunKey"/>: over <see cref="Effective"/>.</summary>
    public static string RunHash(DcaBotConfig config) => DcaConfigSchema.ComputeHash(Effective(config));
}
