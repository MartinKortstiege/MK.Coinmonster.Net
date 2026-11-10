using System.Globalization;

namespace CryptoManager.Net.Bots.Features;

/// <summary>A period of an indicator, with the range a configuration may use (I2).</summary>
public sealed record IndicatorParameter(string DisplayName, int Min, int Max, int Default);

/// <summary>
/// One indicator output a condition can use (I2) - like <see cref="Parameters.ParameterDescriptor"/> for the
/// configuration's numbers: German label, ⓘ text, periods with ranges and defaults, range of a sensible threshold.
/// </summary>
/// <param name="Key">Stable key of the entry ("rsi", "macd.hist", "vwap.week", …).</param>
/// <param name="ThresholdMin">Lowest threshold that makes sense (RSI 0), null = unbounded.</param>
/// <param name="ThresholdMax">Highest (RSI 100), null = unbounded.</param>
public sealed record IndicatorDescriptor(
    string Key,
    FeatureKind Kind,
    string DisplayName,
    IReadOnlyList<IndicatorParameter> Parameters,
    decimal? ThresholdMin,
    decimal? ThresholdMax,
    decimal DefaultThreshold,
    string InfoText)
{
    public MacdOutput? MacdOutput { get; init; }

    public WaveTrendOutput? WaveTrendOutput { get; init; }

    public VwapPeriod? VwapPeriod { get; init; }

    public AvwapAnchor? Anchor { get; init; }

    /// <summary>I4: the periods the optimizer tries - a fixed list, like the presets of the chart (empty = none to vary).</summary>
    public IReadOnlyList<IReadOnlyList<int>> PeriodChoices { get; init; } = [];

    /// <summary>I4: where the optimizer searches a threshold (like <see cref="Parameters.ParameterDescriptor.Search"/>);
    /// null for indicators in price units (EMA, MACD, …) - their scale depends on the pair.</summary>
    public Parameters.SearchRange? ThresholdSearch { get; init; }

    /// <summary>Close, EMA, DEMA, VWAP, POC, anchored VWAP - comparable with the price.</summary>
    public bool IsPriceLike => Kind is FeatureKind.Close or FeatureKind.Ema or FeatureKind.Dema or FeatureKind.Vwap or FeatureKind.Poc or FeatureKind.AnchoredVwap;

    /// <exception cref="ArgumentException">Wrong number of periods or invalid ones (German message).</exception>
    public FeatureDefinition Create(IReadOnlyList<int> periods, FeatureTimeframe timeframe)
    {
        if (periods.Count != Parameters.Count)
        {
            throw new ArgumentException($"{DisplayName} braucht {Parameters.Count} Perioden, nicht {periods.Count}.", nameof(periods));
        }

        return Kind switch
        {
            FeatureKind.Close => FeatureDefinition.Close(timeframe),
            FeatureKind.Ema => FeatureDefinition.Ema(periods[0], timeframe),
            FeatureKind.Dema => FeatureDefinition.Dema(periods[0], timeframe),
            FeatureKind.Rsi => FeatureDefinition.Rsi(periods[0], timeframe),
            FeatureKind.Macd => FeatureDefinition.Macd(periods[0], periods[1], periods[2], MacdOutput!.Value, timeframe),
            FeatureKind.Vwap => FeatureDefinition.Vwap(VwapPeriod!.Value, timeframe),
            FeatureKind.Poc => FeatureDefinition.Poc(VwapPeriod!.Value, timeframe),
            FeatureKind.AnchoredVwap => Anchor == AvwapAnchor.Ath
                ? FeatureDefinition.AnchoredVwapAth(timeframe)
                : FeatureDefinition.AnchoredVwapSwing(Anchor!.Value, periods[0], timeframe),
            _ => FeatureDefinition.WaveTrend(periods[0], periods[1], WaveTrendOutput!.Value, timeframe)
        };
    }

    public FeatureDefinition CreateDefault(FeatureTimeframe timeframe) => Create(Parameters.Select(p => p.Default).ToList(), timeframe);
}

/// <summary>The indicators entry conditions can use (I2) - the one source of their ranges for the validator (V01) and
/// the panel.</summary>
public static class IndicatorCatalog
{
    private static readonly IndicatorParameter[] Macd =
        [new("Schnell", 2, 50, 12), new("Langsam", 3, 100, 26), new("Signal", 2, 50, 9)];

    private static readonly IndicatorParameter[] WaveTrend = [new("Kanal", 2, 50, 10), new("Durchschnitt", 2, 100, 21)];

    private static readonly IReadOnlyList<IReadOnlyList<int>> MacdChoices = [[12, 26, 9], [8, 17, 9], [5, 35, 5]];

    private static readonly IReadOnlyList<IReadOnlyList<int>> WaveTrendChoices = [[10, 21], [9, 18], [12, 26]];

    private static readonly Parameters.SearchRange WaveTrendThresholds = new(-100m, 100m, 10m);

    private static readonly IndicatorParameter[] Swing = [new("Schwankung %", 1, 20, 2)];

    private static readonly IReadOnlyList<IReadOnlyList<int>> SwingChoices = [[1], [2], [3], [5]];

    public static IReadOnlyList<IndicatorDescriptor> All { get; } =
    [
        new("rsi", FeatureKind.Rsi, "RSI", [new("Periode", 2, 100, 14)], 0m, 100m, 35m,
            "Relative Strength Index nach Wilder, 0–100: unter 30 gilt als überverkauft, über 70 als überkauft.")
            { PeriodChoices = [[7], [14], [21], [28]], ThresholdSearch = new(10m, 90m, 5m) },
        new("ema", FeatureKind.Ema, "EMA", [new("Periode", 2, 500, 50)], null, null, 0m,
            "Exponentieller gleitender Durchschnitt des Schlusskurses.") { PeriodChoices = [[20], [50], [100], [200]] },
        new("dema", FeatureKind.Dema, "DEMA", [new("Periode", 2, 500, 20)], null, null, 0m,
            "Doppelter EMA (2·EMA − EMA der EMA) - folgt dem Kurs mit weniger Verzögerung.") { PeriodChoices = [[10], [20], [50], [100]] },
        new("macd.line", FeatureKind.Macd, "MACD-Linie", Macd, null, null, 0m,
            "Schneller minus langsamer EMA des Schlusskurses (in USDT).") { MacdOutput = Features.MacdOutput.Line, PeriodChoices = MacdChoices },
        new("macd.signal", FeatureKind.Macd, "MACD-Signal", Macd, null, null, 0m,
            "EMA der MACD-Linie.") { MacdOutput = Features.MacdOutput.Signal, PeriodChoices = MacdChoices },
        new("macd.hist", FeatureKind.Macd, "MACD-Histogramm", Macd, null, null, 0m,
            "MACD-Linie minus Signal - über 0 steigt das Momentum.") { MacdOutput = Features.MacdOutput.Histogram, PeriodChoices = MacdChoices },
        new("vwap.day", FeatureKind.Vwap, "VWAP Tag", [], null, null, 0m,
            "Volumengewichteter Durchschnittspreis seit 00:00 UTC.") { VwapPeriod = Features.VwapPeriod.Day },
        new("vwap.week", FeatureKind.Vwap, "VWAP Woche", [], null, null, 0m,
            "Volumengewichteter Durchschnittspreis seit Montag 00:00 UTC.") { VwapPeriod = Features.VwapPeriod.Week },
        new("vwap.month", FeatureKind.Vwap, "VWAP Monat", [], null, null, 0m,
            "Volumengewichteter Durchschnittspreis seit dem Monatsersten 00:00 UTC.") { VwapPeriod = Features.VwapPeriod.Month },
        new("wavetrend.wt1", FeatureKind.WaveTrend, "WaveTrend WT1", WaveTrend, -200m, 200m, -60m,
            "WaveTrend-Oszillator (offene Formel von LazyBear): unter −60 überverkauft, über 60 überkauft.")
            { WaveTrendOutput = Features.WaveTrendOutput.Wt1, PeriodChoices = WaveTrendChoices, ThresholdSearch = WaveTrendThresholds },
        new("wavetrend.wt2", FeatureKind.WaveTrend, "WaveTrend WT2", WaveTrend, -200m, 200m, -60m,
            "Signallinie des WaveTrend: Durchschnitt der letzten 4 WT1-Werte.")
            { WaveTrendOutput = Features.WaveTrendOutput.Wt2, PeriodChoices = WaveTrendChoices, ThresholdSearch = WaveTrendThresholds },
        new("close", FeatureKind.Close, "Schlusskurs", [], null, null, 0m,
            "Schlusskurs der letzten abgeschlossenen Kerze des Intervalls (z. B. Tagesschluss)."),
        new("poc.day", FeatureKind.Poc, "POC Vortag", [], null, null, 0m,
            "Point of Control des Vortags (UTC): der Preis mit dem meisten Volumen im Volumenprofil seiner 1m-Kerzen. Gilt ab 00:00 UTC des Folgetags.")
            { VwapPeriod = Features.VwapPeriod.Day },
        new("poc.week", FeatureKind.Poc, "POC Vorwoche", [], null, null, 0m,
            "Point of Control der Vorwoche (Montag–Sonntag UTC). Gilt ab Montag 00:00 UTC.") { VwapPeriod = Features.VwapPeriod.Week },
        new("avwap.ath", FeatureKind.AnchoredVwap, "Anchored VWAP ATH", [], null, null, 0m,
            "VWAP seit dem höchsten Hoch der ganzen Historie (1h-Kerzen des Binance-Archivs seit seinem Beginn).") { Anchor = AvwapAnchor.Ath },
        new("avwap.swinglow", FeatureKind.AnchoredVwap, "Anchored VWAP Swing-Tief", Swing, null, null, 0m,
            "VWAP seit dem letzten Zickzack-Tief, das ein Anstieg um die Schwankung bestätigt hat (1h). Gilt erst ab der Bestätigung - " +
            "im Chart beginnt die Linie früher, am Tief selbst.") { Anchor = AvwapAnchor.SwingLow, PeriodChoices = SwingChoices },
        new("avwap.swinghigh", FeatureKind.AnchoredVwap, "Anchored VWAP Swing-Hoch", Swing, null, null, 0m,
            "VWAP seit dem letzten Zickzack-Hoch, das ein Rückgang um die Schwankung bestätigt hat (1h). Gilt erst ab der Bestätigung.")
            { Anchor = AvwapAnchor.SwingHigh, PeriodChoices = SwingChoices }
    ];

    /// <summary>I4: the intervals the optimizer tries for a condition (the template's own is always added).</summary>
    public static IReadOnlyList<FeatureTimeframe> TimeframeChoices { get; } = [FeatureTimeframe.M15, FeatureTimeframe.H1, FeatureTimeframe.H4];

    public static IndicatorDescriptor Get(string key) => All.First(d => d.Key == key);

    /// <summary>The catalog entry of a feature (its lag ignored).</summary>
    public static IndicatorDescriptor Of(FeatureDefinition definition) => definition.Kind switch
    {
        FeatureKind.Macd => Get("macd." + definition.Output),
        FeatureKind.WaveTrend => Get("wavetrend." + definition.Output),
        FeatureKind.Vwap => Get("vwap." + definition.VwapPeriod!.Value.ToString().ToLowerInvariant()),
        FeatureKind.Poc => Get("poc." + definition.VwapPeriod!.Value.ToString().ToLowerInvariant()),
        FeatureKind.AnchoredVwap => Get("avwap." + definition.Anchor!.Value.ToString().ToLowerInvariant()),
        _ => Get(definition.Kind.ToString().ToLowerInvariant())
    };

    /// <summary>German errors of a feature a configuration uses: periods outside the catalog's ranges, a lag (only
    /// the engine asks for earlier values).</summary>
    public static IReadOnlyList<string> Check(FeatureDefinition definition)
    {
        var errors = new List<string>();
        if (definition.Lag != 0)
        {
            errors.Add($"{definition.Name}: Ein Versatz [{definition.Lag}] ist in einer Bedingung nicht erlaubt.");
        }

        var descriptor = Of(definition);
        for (var i = 0; i < descriptor.Parameters.Count; i++)
        {
            var parameter = descriptor.Parameters[i];
            var value = definition.Periods[i];
            if (value < parameter.Min || value > parameter.Max)
            {
                errors.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{definition.Name}: {descriptor.DisplayName} {parameter.DisplayName} {value} liegt außerhalb von {parameter.Min} – {parameter.Max}."));
            }
        }

        return errors;
    }
}
