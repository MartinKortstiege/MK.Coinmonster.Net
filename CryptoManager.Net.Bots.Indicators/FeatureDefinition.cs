using System.Globalization;
using System.Text.RegularExpressions;
using CryptoManager.Net.Indicators;

namespace CryptoManager.Net.Bots.Indicators;

public enum FeatureKind
{
    /// <summary>Close of the last finished candle of the interval.</summary>
    Close,
    Ema,
    Dema,

    /// <summary>Wilder RSI, 0–100.</summary>
    Rsi,
    Macd,

    /// <summary>Session VWAP, reset each UTC day/week/month.</summary>
    Vwap,

    /// <summary>LazyBear's open WaveTrend formula (not "Wellenanker", whose source is closed).</summary>
    WaveTrend
}

public enum MacdOutput
{
    Line,
    Signal,
    Histogram
}

public enum WaveTrendOutput
{
    Wt1,
    Wt2
}

/// <summary>
/// One indicator value a bot can see (I1): indicator, parameters, interval and output, with a stable name like
/// <c>rsi(14)@1h</c>, <c>macd(12,26,9).hist@4h</c>, <c>vwap(day)@1m</c>, <c>wavetrend(10,21).wt1@15m</c>,
/// <c>close@1d</c> - the key in <see cref="Market.MarketContext.Features"/> and in a configuration. Equal by name.
/// </summary>
/// <remarks>
/// <para><b>Warm-up (parity backtest ↔ live, ARCHITEKTUR §9.4):</b> EMA- and Wilder-based values depend on where the
/// calculation started; the influence of the start decays geometrically. <see cref="WarmupCandles"/> candles of the
/// interval make a value computed over just that window equal to the one over any longer history (relative deviation
/// &lt; 1e-6, tested): EMA 12·p (factor (1 − 2/(p+1))^n ≈ e^(−24)), DEMA 15·p (EMA of an EMA decays as n·(1−α)^n), RSI 20·p
/// (Wilder factor (1 − 1/p)^n ≈ e^(−19)), MACD 12·(slow + signal), WaveTrend 12·(2·n1 + n2) + 4. A VWAP resets: it is exact
/// once the data reaches back to the start of its day/week/month. A value is "not available" until then - a live bot
/// computes over exactly such a window, the backtest over the whole series, and both see the same numbers.</para>
/// </remarks>
public sealed partial class FeatureDefinition : IEquatable<FeatureDefinition>
{
    public const int MaxPeriod = 500;

    private FeatureDefinition(FeatureKind kind, IReadOnlyList<int> periods, IndicatorMath.VwapResetPeriod? vwapPeriod, string? output, FeatureTimeframe timeframe)
    {
        Kind = kind;
        Periods = periods;
        VwapPeriod = vwapPeriod;
        Output = output;
        Timeframe = timeframe;
        Name = BuildName();
    }

    public FeatureKind Kind { get; }

    /// <summary>EMA/DEMA/RSI: [period]; MACD: [fast, slow, signal]; WaveTrend: [channel, average]; else empty.</summary>
    public IReadOnlyList<int> Periods { get; }

    public IndicatorMath.VwapResetPeriod? VwapPeriod { get; }

    /// <summary>"line"/"signal"/"hist" (MACD), "wt1"/"wt2" (WaveTrend), else null.</summary>
    public string? Output { get; }

    public FeatureTimeframe Timeframe { get; }

    /// <summary>The stable name, e.g. "rsi(14)@1h".</summary>
    public string Name { get; }

    /// <summary>Candles of <see cref="Timeframe"/> up to and including the evaluated one before a value counts (see
    /// remarks); not used for <see cref="FeatureKind.Vwap"/>.</summary>
    public int WarmupCandles => Kind switch
    {
        FeatureKind.Close => 1,
        FeatureKind.Ema => 12 * Periods[0],
        FeatureKind.Dema => 15 * Periods[0],
        FeatureKind.Rsi => 20 * Periods[0],
        FeatureKind.Macd => 12 * (Periods[1] + Periods[2]),
        FeatureKind.WaveTrend => 12 * (2 * Periods[0] + Periods[1]) + 4,
        _ => 1
    };

    /// <summary>History needed before the first value is wanted: the warm-up candles plus one interval (a first bucket
    /// cut off by the start of the data); for a VWAP its whole reset period plus one interval.</summary>
    public TimeSpan Warmup => Kind == FeatureKind.Vwap
        ? VwapPeriod switch
        {
            IndicatorMath.VwapResetPeriod.Day => TimeSpan.FromDays(1),
            IndicatorMath.VwapResetPeriod.Week => TimeSpan.FromDays(7),
            _ => TimeSpan.FromDays(31)
        } + Timeframe.Duration()
        : Timeframe.Duration() * (WarmupCandles + 1);

    /// <summary>The longest <see cref="Warmup"/> of several features (zero for none).</summary>
    public static TimeSpan MaxWarmup(IEnumerable<FeatureDefinition> definitions) => definitions.Select(d => d.Warmup).DefaultIfEmpty(TimeSpan.Zero).Max();

    /// <summary>Where a backtest starting at <paramref name="periodStart"/> has to load its 1m history from: the
    /// longest warm-up before it, rounded down to a UTC day start (so the first 1h/4h/1d candle is whole).</summary>
    public static DateTime HistoryStart(IEnumerable<FeatureDefinition> definitions, DateTime periodStart)
    {
        var start = DateTime.SpecifyKind(periodStart, DateTimeKind.Utc) - MaxWarmup(definitions);
        return new DateTime(start.Year, start.Month, start.Day, 0, 0, 0, DateTimeKind.Utc);
    }

    // ================================================================================== factories

    public static FeatureDefinition Close(FeatureTimeframe timeframe) => new(FeatureKind.Close, [], null, null, timeframe);

    public static FeatureDefinition Ema(int period, FeatureTimeframe timeframe) => new(FeatureKind.Ema, [CheckPeriod(period, 1)], null, null, timeframe);

    public static FeatureDefinition Dema(int period, FeatureTimeframe timeframe) => new(FeatureKind.Dema, [CheckPeriod(period, 1)], null, null, timeframe);

    public static FeatureDefinition Rsi(int period, FeatureTimeframe timeframe) => new(FeatureKind.Rsi, [CheckPeriod(period, 2)], null, null, timeframe);

    public static FeatureDefinition Macd(int fast, int slow, int signal, MacdOutput output, FeatureTimeframe timeframe)
    {
        CheckPeriod(fast, 1);
        CheckPeriod(slow, 2);
        CheckPeriod(signal, 1);
        if (fast >= slow)
        {
            throw new ArgumentException($"MACD: fast ({fast}) must be shorter than slow ({slow}).", nameof(fast));
        }

        return new FeatureDefinition(FeatureKind.Macd, [fast, slow, signal], null, output switch
        {
            MacdOutput.Line => "line",
            MacdOutput.Signal => "signal",
            _ => "hist"
        }, timeframe);
    }

    public static FeatureDefinition Vwap(IndicatorMath.VwapResetPeriod period, FeatureTimeframe timeframe) => new(FeatureKind.Vwap, [], period, null, timeframe);

    public static FeatureDefinition WaveTrend(int channelLength, int averageLength, WaveTrendOutput output, FeatureTimeframe timeframe)
        => new(FeatureKind.WaveTrend, [CheckPeriod(channelLength, 1), CheckPeriod(averageLength, 1)], null, output == WaveTrendOutput.Wt1 ? "wt1" : "wt2", timeframe);

    // ================================================================================== name

    /// <exception cref="FormatException">Not a feature name (German message).</exception>
    public static FeatureDefinition Parse(string name)
        => TryParse(name, out var definition, out var error) ? definition : throw new FormatException(error);

    public static bool TryParse(string name, out FeatureDefinition definition) => TryParse(name, out definition, out _);

    private static bool TryParse(string name, out FeatureDefinition definition, out string error)
    {
        definition = null!;
        var match = NamePattern().Match(name?.Trim() ?? string.Empty);
        if (!match.Success)
        {
            error = $"„{name}“ ist kein Indikator-Name (z. B. rsi(14)@1h, macd(12,26,9).hist@4h, vwap(day)@1m).";
            return false;
        }

        if (!FeatureTimeframes.TryParse(match.Groups["tf"].Value, out var timeframe))
        {
            error = $"„{match.Groups["tf"].Value}“ ist kein Intervall (1m, 5m, 15m, 1h, 4h, 1d).";
            return false;
        }

        var kind = match.Groups["kind"].Value;
        var args = match.Groups["args"].Success ? match.Groups["args"].Value.Split(',') : [];
        var output = match.Groups["out"].Success ? match.Groups["out"].Value : null;
        try
        {
            definition = (kind, args.Length, output) switch
            {
                ("close", 0, null) => Close(timeframe),
                ("ema", 1, null) => Ema(Int(args[0]), timeframe),
                ("dema", 1, null) => Dema(Int(args[0]), timeframe),
                ("rsi", 1, null) => Rsi(Int(args[0]), timeframe),
                ("macd", 3, "line") => Macd(Int(args[0]), Int(args[1]), Int(args[2]), MacdOutput.Line, timeframe),
                ("macd", 3, "signal") => Macd(Int(args[0]), Int(args[1]), Int(args[2]), MacdOutput.Signal, timeframe),
                ("macd", 3, "hist") => Macd(Int(args[0]), Int(args[1]), Int(args[2]), MacdOutput.Histogram, timeframe),
                ("vwap", 1, null) when VwapPeriodOf(args[0]) is { } period => Vwap(period, timeframe),
                ("wavetrend", 2, "wt1") => WaveTrend(Int(args[0]), Int(args[1]), WaveTrendOutput.Wt1, timeframe),
                ("wavetrend", 2, "wt2") => WaveTrend(Int(args[0]), Int(args[1]), WaveTrendOutput.Wt2, timeframe),
                _ => throw new FormatException($"„{name}“: unbekannter Indikator oder falsche Parameter/Ausgabe.")
            };
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
        {
            error = ex.Message;
            return false;
        }

        error = string.Empty;
        return true;

        static int Int(string text) => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
    }

    private static IndicatorMath.VwapResetPeriod? VwapPeriodOf(string text) => text switch
    {
        "day" => IndicatorMath.VwapResetPeriod.Day,
        "week" => IndicatorMath.VwapResetPeriod.Week,
        "month" => IndicatorMath.VwapResetPeriod.Month,
        _ => null
    };

    private string BuildName()
    {
        var kind = Kind.ToString().ToLowerInvariant();
        var args = Kind switch
        {
            FeatureKind.Close => string.Empty,
            FeatureKind.Vwap => $"({VwapPeriod!.Value.ToString().ToLowerInvariant()})",
            _ => $"({string.Join(',', Periods.Select(p => p.ToString(CultureInfo.InvariantCulture)))})"
        };
        return $"{kind}{args}{(Output != null ? "." + Output : string.Empty)}@{Timeframe.Label()}";
    }

    private static int CheckPeriod(int period, int min)
    {
        if (period < min || period > MaxPeriod)
        {
            throw new ArgumentOutOfRangeException(nameof(period), period, $"Periode {period} liegt nicht zwischen {min} und {MaxPeriod}.");
        }

        return period;
    }

    [GeneratedRegex(@"^(?<kind>[a-z]+)(\((?<args>[a-z0-9]+(,[0-9]+)*)\))?(\.(?<out>[a-z0-9]+))?@(?<tf>[0-9]+[mhd])$")]
    private static partial Regex NamePattern();

    // ================================================================================== equality

    public bool Equals(FeatureDefinition? other) => other is not null && Name == other.Name;

    public override bool Equals(object? obj) => Equals(obj as FeatureDefinition);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);

    public override string ToString() => Name;
}
