using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Indicators;

/// <summary>
/// Hands the engine the indicator features known at every candle close (I1): each definition computed once over the
/// whole 1m series (warm-up history before the simulated period included), then looked up per close. A value of a
/// higher interval counts only from the end of its candle - a 1h value changes at full hours, never in between.
/// Features not available yet (warm-up, VWAP period not covered) are missing from
/// <see cref="MarketContext.Features"/>.
/// </summary>
/// <remarks>Immutable after construction - safe to share between parallel runs (optimizer).</remarks>
public sealed class IndicatorMarketContextProvider : IMarketContextProvider
{
    private readonly FeatureSeries[] _series;

    /// <param name="minutes">1m candles from before the simulated period (warm-up, <see cref="FeatureDefinition.MaxWarmup"/>)
    /// to its end.</param>
    public IndicatorMarketContextProvider(CandleSeries minutes, IEnumerable<FeatureDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(minutes);
        ArgumentNullException.ThrowIfNull(definitions);

        // Each indicator once; its lagged values (cross conditions) are the same series shifted.
        var wanted = definitions.Distinct().OrderBy(d => d.Name, StringComparer.Ordinal).ToList();
        var current = wanted.Select(d => d.Current).Distinct().ToDictionary(d => d, d => IndicatorFeatures.Compute(d, minutes));
        _series = wanted.Select(d => d.Lag == 0 ? current[d] : IndicatorFeatures.Lagged(current[d.Current], d)).ToArray();
        Definitions = _series.Select(s => s.Definition).ToList();
        Identity = $"indicators-v{IndicatorFeatures.Version};{string.Join(',', Definitions.Select(d => d.Name))};{DataFingerprint.Compute(minutes)}";
    }

    public IReadOnlyList<FeatureDefinition> Definitions { get; }

    /// <summary>Calculation version, features and the whole input series (history included) - part of the run key.</summary>
    public string Identity { get; }

    public MarketContext? GetContext(DateTime closeTime)
    {
        var time = new DateTimeOffset(DateTime.SpecifyKind(closeTime, DateTimeKind.Utc)).ToUnixTimeSeconds();
        var features = new Dictionary<string, double>(_series.Length, StringComparer.Ordinal);
        foreach (var series in _series)
        {
            if (series.ValueAt(time) is { } value)
            {
                features[series.Definition.Name] = value;
            }
        }

        return new MarketContext(closeTime, MarketPhase.Unknown, features);
    }

    /// <summary>When the feature's first value becomes known; null if never (not enough history in the series).</summary>
    public DateTime? AvailableFrom(FeatureDefinition definition) => _series.FirstOrDefault(s => s.Definition.Equals(definition))?.FirstAvailable;

    /// <summary>German notices for features a run over [<paramref name="periodStart"/>, <paramref name="periodEnd"/>)
    /// can't see from its first close on - too little history before the start.</summary>
    public IReadOnlyList<string> AvailabilityNotices(DateTime periodStart, DateTime periodEnd)
    {
        var firstClose = periodStart.AddMinutes(1);
        var notices = new List<string>();
        foreach (var definition in Definitions)
        {
            var available = AvailableFrom(definition);
            if (available is { } at && at <= firstClose)
            {
                continue;
            }

            notices.Add(available is { } later && later < periodEnd
                ? $"Indikator {definition.Name}: zu wenig Historie vor dem Start – erst ab {later.ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture)} UTC verfügbar, vorher „nicht verfügbar“."
                : $"Indikator {definition.Name}: zu wenig Historie – im ganzen Zeitraum „nicht verfügbar“.");
        }

        return notices;
    }
}
