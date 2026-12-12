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
/// <remarks>Immutable after construction - safe to share between parallel runs. For the optimizer (I4) it is the job's
/// <see cref="IFeatureContextSource"/>: computed once over every feature the search can reach, each run reads a view
/// (<see cref="For"/>) with the same values and identity.</remarks>
public sealed class IndicatorMarketContextProvider : IMarketContextProvider, IFeatureContextSource
{
    private readonly FeatureSeries[] _series;
    private readonly Dictionary<FeatureDefinition, FeatureSeries> _byDefinition;

    /// <param name="minutes">1m candles from before the simulated period (warm-up, <see cref="FeatureDefinition.MaxWarmup"/>)
    /// to its end.</param>
    /// <param name="parallel">Compute the indicators on several threads (a job's many features, I4) - same values.</param>
    /// <param name="hours">DCA-20: 1h candles of the whole history for anchored VWAPs (the archive since its start, up to
    /// the end of <paramref name="minutes"/>); null = the minutes aggregated.</param>
    public IndicatorMarketContextProvider(CandleSeries minutes, IEnumerable<FeatureDefinition> definitions, bool parallel = false, CandleSeries? hours = null)
    {
        ArgumentNullException.ThrowIfNull(minutes);
        ArgumentNullException.ThrowIfNull(definitions);

        // Each indicator once; its lagged values (cross conditions) are the same series shifted.
        var wanted = definitions.Distinct().OrderBy(d => d.Name, StringComparer.Ordinal).ToList();
        var currents = wanted.Select(d => d.Current).Distinct().ToList();
        var computed = parallel
            ? currents.AsParallel().AsOrdered().Select(d => IndicatorFeatures.Compute(d, minutes, hours)).ToList()
            : currents.Select(d => IndicatorFeatures.Compute(d, minutes, hours)).ToList();
        var current = currents.Zip(computed).ToDictionary(p => p.First, p => p.Second);
        _series = wanted.Select(d => d.Lag == 0 ? current[d] : IndicatorFeatures.Lagged(current[d.Current], d)).ToArray();
        _byDefinition = _series.ToDictionary(s => s.Definition);
        Definitions = _series.Select(s => s.Definition).ToList();
        var hourly = hours != null && Definitions.Any(d => d.NeedsHourlyHistory) ? ";1h:" + DataFingerprint.Compute(hours) : string.Empty;
        Identity = $"indicators-v{IndicatorFeatures.Version};{string.Join(',', Definitions.Select(d => d.Name))};{DataFingerprint.Compute(minutes)}{hourly}";
    }

    /// <summary>A view on some of <paramref name="source"/>'s series - nothing computed again.</summary>
    private IndicatorMarketContextProvider(IndicatorMarketContextProvider source, FeatureSeries[] series)
    {
        _series = series;
        _byDefinition = series.ToDictionary(s => s.Definition);
        Definitions = series.Select(s => s.Definition).ToList();
        Identity = source.Identity;
    }

    public IReadOnlyList<FeatureDefinition> Definitions { get; }

    /// <summary>Calculation version, features and the whole input series (history included) - part of the run key. A
    /// view (<see cref="For"/>) has its source's: what it reads was computed exactly as there.</summary>
    public string Identity { get; }

    /// <summary>The memory of the computed values (I4: measured per job) - candle ends and values of every series; lagged
    /// series share the ends of their current one.</summary>
    public long MemoryBytes
        => _series.Select(s => s.KnownAtUnix).Distinct().Sum(a => (long)a.Length * sizeof(long))
           + _series.Sum(s => (long)s.Values.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<double?>());

    /// <summary>A view on the features one run reads (I4) - same values, same identity.</summary>
    /// <exception cref="ArgumentException">A feature this provider doesn't hold.</exception>
    public IMarketContextProvider For(IReadOnlyCollection<FeatureDefinition> features)
    {
        ArgumentNullException.ThrowIfNull(features);
        var series = features.Distinct().OrderBy(d => d.Name, StringComparer.Ordinal)
            .Select(d => _byDefinition.TryGetValue(d, out var s) ? s : throw new ArgumentException($"Feature {d.Name} was not computed for this job.", nameof(features)))
            .ToArray();
        return new IndicatorMarketContextProvider(this, series);
    }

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
