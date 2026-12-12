using System.Text.Json;
using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>One "Schnelle Einrichtung" preset - defined by ladder COVERAGE, not by step (ARCHITEKTUR §5.2).</summary>
/// <param name="Key">Stable key ("ShortTerm", "MidTerm", "LongTerm").</param>
/// <param name="DisplayName">German UI label ("Kurzfristig", ...).</param>
/// <param name="BaseSharePct">Share of the initial margin used for the base order.</param>
/// <param name="CoveragePct">Distance of the last averaging order from the anchor.</param>
public sealed record DcaPreset(
    string Key,
    string DisplayName,
    decimal BaseSharePct,
    int AveragingCount,
    decimal CoveragePct,
    decimal StepMultiplier,
    decimal AmountMultiplier,
    int MaxActive,
    decimal TakeProfitPct);

/// <summary>
/// Builds configs from the presets in the embedded <c>Presets/dca-presets.json</c>. The presets are DATA on purpose:
/// they are starting values to calibrate via backtests, and stage 3 replaces them with optimized ones per symbol or
/// market phase without a code change.
/// </summary>
/// <remarks>
/// No silent correction: a preset combined with a high leverage can produce a ladder that runs into liquidation -
/// <see cref="DcaConfigValidator"/> reports that (V04) and offers the leverage fix; the factory never adjusts
/// anything behind the user's back.
/// </remarks>
public static class DcaPresetFactory
{
    private const string ResourceName = "CryptoManager.Net.Bots.Dca.Presets.dca-presets.json";

    public static IReadOnlyList<DcaPreset> Presets { get; } = LoadPresets();

    public static DcaPreset Get(string key)
        => Presets.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase))
           ?? throw new ArgumentException($"Unknown DCA preset '{key}'.", nameof(key));

    /// <summary>
    /// A complete config from a preset. Base margin = initial margin × base share (rounded to cents), the rest goes
    /// to the averaging orders; the step is derived from the preset's coverage (§5.2) and rounded to the catalog's
    /// 0.01 % input step, so the resulting coverage can differ from the preset's by a few hundredths of a percent.
    /// Everything the preset doesn't define keeps the documented default.
    /// </summary>
    public static DcaBotConfig Create(string presetKey, decimal initialMargin, decimal leverage, MarginMode marginMode,
        TradeDirection direction, string symbol, string exchange)
    {
        var preset = Get(presetKey);
        var baseMargin = Math.Round(initialMargin * preset.BaseSharePct / 100, 2, MidpointRounding.AwayFromZero);
        var stepPct = Math.Round(DcaLadder.StepForCoverage(preset.CoveragePct, preset.StepMultiplier, preset.AveragingCount), 2, MidpointRounding.AwayFromZero);

        var defaults = DcaBotConfig.CreateDefault(exchange, symbol, direction);
        return defaults with
        {
            Leverage = leverage,
            MarginMode = marginMode,
            BaseOrder = defaults.BaseOrder with { Margin = baseMargin },
            Averaging = defaults.Averaging with
            {
                Margin = initialMargin - baseMargin,
                Count = preset.AveragingCount,
                StepPct = stepPct,
                StepMultiplier = preset.StepMultiplier,
                AmountMultiplier = preset.AmountMultiplier,
                MaxActive = Math.Max(1, Math.Min(preset.MaxActive, preset.AveragingCount))
            },
            TakeProfit = defaults.TakeProfit with { Pct = preset.TakeProfitPct }
        };
    }

    private static IReadOnlyList<DcaPreset> LoadPresets()
    {
        using var stream = typeof(DcaPresetFactory).Assembly.GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' is missing.");
        var file = JsonSerializer.Deserialize<PresetFile>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                   ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' is empty.");
        return file.Presets;
    }

    private sealed record PresetFile(IReadOnlyList<DcaPreset> Presets);
}
