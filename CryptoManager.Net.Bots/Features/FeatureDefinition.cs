using System.Globalization;
using System.Text.RegularExpressions;

namespace CryptoManager.Net.Bots.Features;

/// <summary>The interval a feature is computed on - built from the 1m candles by the host's calculation.</summary>
public enum FeatureTimeframe
{
    M1,
    M5,
    M15,
    H1,
    H4,
    D1
}

public static class FeatureTimeframes
{
    public static IReadOnlyList<FeatureTimeframe> All { get; } = Enum.GetValues<FeatureTimeframe>();

    public static TimeSpan Duration(this FeatureTimeframe timeframe) => timeframe switch
    {
        FeatureTimeframe.M1 => TimeSpan.FromMinutes(1),
        FeatureTimeframe.M5 => TimeSpan.FromMinutes(5),
        FeatureTimeframe.M15 => TimeSpan.FromMinutes(15),
        FeatureTimeframe.H1 => TimeSpan.FromHours(1),
        FeatureTimeframe.H4 => TimeSpan.FromHours(4),
        _ => TimeSpan.FromDays(1)
    };

    /// <summary>"1m", "5m", "15m", "1h", "4h", "1d" - the part after "@" of a feature name.</summary>
    public static string Label(this FeatureTimeframe timeframe) => timeframe switch
    {
        FeatureTimeframe.M1 => "1m",
        FeatureTimeframe.M5 => "5m",
        FeatureTimeframe.M15 => "15m",
        FeatureTimeframe.H1 => "1h",
        FeatureTimeframe.H4 => "4h",
        _ => "1d"
    };

    public static bool TryParse(string label, out FeatureTimeframe timeframe)
    {
        foreach (var candidate in All)
        {
            if (candidate.Label() == label)
            {
                timeframe = candidate;
                return true;
            }
        }

        timeframe = default;
        return false;
    }
}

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
    WaveTrend,

    /// <summary>DCA-20: point of control of the last completed UTC day/week (volume profile of its 1m candles).</summary>
    Poc,

    /// <summary>DCA-20: VWAP from an anchor - the all-time high, or the last confirmed zigzag swing low/high (1h candles).</summary>
    AnchoredVwap
}

/// <summary>Where an <see cref="FeatureKind.AnchoredVwap"/> starts.</summary>
public enum AvwapAnchor
{
    /// <summary>The highest high of the whole history (the archive since its start).</summary>
    Ath,

    /// <summary>The last zigzag low confirmed by a rise of p % - known from the confirming candle on, not before.</summary>
    SwingLow,

    /// <summary>The last zigzag high confirmed by a fall of p %.</summary>
    SwingHigh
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

/// <summary>When a session VWAP starts over (UTC).</summary>
public enum VwapPeriod
{
    Day,
    Week,
    Month
}

/// <summary>
/// One indicator value a bot can see (I1): indicator, parameters, interval and output, with a stable name like
/// <c>rsi(14)@1h</c>, <c>macd(12,26,9).hist@4h</c>, <c>vwap(day)@1m</c>, <c>wavetrend(10,21).wt1@15m</c>,
/// <c>close@1d</c> - the key in <see cref="Market.MarketContext.Features"/> and in a configuration's entry conditions.
/// A <see cref="Lag"/> asks for the value <c>k</c> candles of the interval earlier (<c>rsi(14)@1h[1]</c>) - what a cross
/// condition compares with. Equal by name. Only the definition lives here (pure, E2); the math is the host's
/// (CryptoManager.Net.Bots.Indicators over CryptoManager.Net.Indicators).
/// </summary>
/// <remarks>
/// <para><b>Warm-up (parity backtest ↔ live, ARCHITEKTUR §9.4):</b> EMA- and Wilder-based values depend on where the
/// calculation started; the influence of the start decays geometrically. <see cref="WarmupCandles"/> candles of the
/// interval make a value computed over just that window equal to the one over any longer history (relative deviation
/// &lt; 1e-6, tested): EMA 12·p (factor (1 − 2/(p+1))^n ≈ e^(−24)), DEMA 15·p (EMA of an EMA decays as n·(1−α)^n), RSI 20·p
/// (Wilder factor (1 − 1/p)^n ≈ e^(−19)), MACD 12·(slow + signal), WaveTrend 12·(2·n1 + n2) + 4, plus the lag. A VWAP
/// resets: it is exact once the data reaches back to the start of its day/week/month. A value is "not available" until
/// then - a live bot computes over exactly such a window, the backtest over the whole series, and both see the same
/// numbers.</para>
/// </remarks>
public sealed partial class FeatureDefinition : IEquatable<FeatureDefinition>
{
    public const int MaxPeriod = 500;
    public const int MaxLag = 50;

    private FeatureDefinition(FeatureKind kind, IReadOnlyList<int> periods, VwapPeriod? vwapPeriod, string? output, FeatureTimeframe timeframe, int lag,
        AvwapAnchor? anchor = null)
    {
        Kind = kind;
        Periods = periods;
        VwapPeriod = vwapPeriod;
        Output = output;
        Timeframe = timeframe;
        Lag = lag;
        Anchor = anchor;
        Name = BuildName();
    }

    public FeatureKind Kind { get; }

    /// <summary>EMA/DEMA/RSI: [period]; MACD: [fast, slow, signal]; WaveTrend: [channel, average]; swing anchored VWAP:
    /// [swing %]; else empty.</summary>
    public IReadOnlyList<int> Periods { get; }

    /// <summary>VWAP: its reset period; POC: the period whose profile counts.</summary>
    public VwapPeriod? VwapPeriod { get; }

    /// <summary>Anchored VWAP: its anchor.</summary>
    public AvwapAnchor? Anchor { get; }

    /// <summary>"line"/"signal"/"hist" (MACD), "wt1"/"wt2" (WaveTrend), else null.</summary>
    public string? Output { get; }

    public FeatureTimeframe Timeframe { get; }

    /// <summary>Candles of <see cref="Timeframe"/> back; 0 = the latest finished one.</summary>
    public int Lag { get; }

    /// <summary>The stable name, e.g. "rsi(14)@1h" or "rsi(14)@1h[2]".</summary>
    public string Name { get; }

    /// <summary>Price-like values (in the quote currency, comparable with the close): close, EMA, DEMA, VWAP, POC, anchored VWAP.</summary>
    public bool IsPriceLike => Kind is FeatureKind.Close or FeatureKind.Ema or FeatureKind.Dema or FeatureKind.Vwap or FeatureKind.Poc or FeatureKind.AnchoredVwap;

    /// <summary>DCA-20: computed on 1h candles of the whole history (anchored VWAP) - the host loads them apart from the
    /// 1m warm-up (years of 1m candles would be needed otherwise).</summary>
    public bool NeedsHourlyHistory => Kind == FeatureKind.AnchoredVwap;

    /// <summary>The same feature without lag.</summary>
    public FeatureDefinition Current => Lag == 0 ? this : WithLag(0);

    public FeatureDefinition WithLag(int lag)
    {
        if (lag < 0 || lag > MaxLag)
        {
            throw new ArgumentOutOfRangeException(nameof(lag), lag, $"Versatz {lag} liegt nicht zwischen 0 und {MaxLag}.");
        }

        return lag == Lag ? this : new FeatureDefinition(Kind, Periods, VwapPeriod, Output, Timeframe, lag, Anchor);
    }

    /// <summary>Candles of <see cref="Timeframe"/> up to and including the evaluated one before a value counts (see
    /// remarks), the lag included; not used for <see cref="FeatureKind.Vwap"/>.</summary>
    public int WarmupCandles => Lag + Kind switch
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
    /// cut off by the start of the data); for a VWAP its whole reset period plus the lag and one interval; for a POC the
    /// whole previous period and the running one; an anchored VWAP reads its own 1h history (<see cref="NeedsHourlyHistory"/>).</summary>
    public TimeSpan Warmup => Kind switch
    {
        FeatureKind.Vwap => PeriodLength(VwapPeriod!.Value) + Timeframe.Duration() * (Lag + 1),
        FeatureKind.Poc => 2 * PeriodLength(VwapPeriod!.Value) + Timeframe.Duration() * (Lag + 1),
        FeatureKind.AnchoredVwap => Timeframe.Duration() * (Lag + 1),
        _ => Timeframe.Duration() * (WarmupCandles + 1)
    };

    private static TimeSpan PeriodLength(VwapPeriod period) => period switch
    {
        Features.VwapPeriod.Day => TimeSpan.FromDays(1),
        Features.VwapPeriod.Week => TimeSpan.FromDays(7),
        _ => TimeSpan.FromDays(31)
    };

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

    public static FeatureDefinition Close(FeatureTimeframe timeframe) => new(FeatureKind.Close, [], null, null, timeframe, 0);

    public static FeatureDefinition Ema(int period, FeatureTimeframe timeframe) => new(FeatureKind.Ema, [CheckPeriod(period, 1)], null, null, timeframe, 0);

    public static FeatureDefinition Dema(int period, FeatureTimeframe timeframe) => new(FeatureKind.Dema, [CheckPeriod(period, 1)], null, null, timeframe, 0);

    public static FeatureDefinition Rsi(int period, FeatureTimeframe timeframe) => new(FeatureKind.Rsi, [CheckPeriod(period, 2)], null, null, timeframe, 0);

    public static FeatureDefinition Macd(int fast, int slow, int signal, MacdOutput output, FeatureTimeframe timeframe)
    {
        CheckPeriod(fast, 1);
        CheckPeriod(slow, 2);
        CheckPeriod(signal, 1);
        if (fast >= slow)
        {
            throw new ArgumentException($"MACD: Die schnelle Periode ({fast}) muss kürzer sein als die langsame ({slow}).", nameof(fast));
        }

        return new FeatureDefinition(FeatureKind.Macd, [fast, slow, signal], null, output switch
        {
            MacdOutput.Line => "line",
            MacdOutput.Signal => "signal",
            _ => "hist"
        }, timeframe, 0);
    }

    public static FeatureDefinition Vwap(VwapPeriod period, FeatureTimeframe timeframe) => new(FeatureKind.Vwap, [], period, null, timeframe, 0);

    public static FeatureDefinition WaveTrend(int channelLength, int averageLength, WaveTrendOutput output, FeatureTimeframe timeframe)
        => new(FeatureKind.WaveTrend, [CheckPeriod(channelLength, 1), CheckPeriod(averageLength, 1)], null, output == WaveTrendOutput.Wt1 ? "wt1" : "wt2",
            timeframe, 0);

    /// <summary>DCA-20: POC of the last completed day or week; a month comes later.</summary>
    public static FeatureDefinition Poc(VwapPeriod period, FeatureTimeframe timeframe)
        => period == Features.VwapPeriod.Month
            ? throw new ArgumentException("POC: nur Tag oder Woche (der Monat folgt später).", nameof(period))
            : new(FeatureKind.Poc, [], period, null, timeframe, 0);

    /// <summary>DCA-20: VWAP from the all-time high.</summary>
    public static FeatureDefinition AnchoredVwapAth(FeatureTimeframe timeframe) => new(FeatureKind.AnchoredVwap, [], null, null, timeframe, 0, AvwapAnchor.Ath);

    /// <summary>DCA-20: VWAP from the last zigzag swing low/high confirmed by a move of swingPct %.</summary>
    public static FeatureDefinition AnchoredVwapSwing(AvwapAnchor anchor, int swingPct, FeatureTimeframe timeframe)
        => anchor == AvwapAnchor.Ath
            ? AnchoredVwapAth(timeframe)
            : new(FeatureKind.AnchoredVwap, [CheckPercent(swingPct)], null, null, timeframe, 0, anchor);

    public const int MaxSwingPct = 50;

    private static int CheckPercent(int swingPct)
        => swingPct is < 1 or > MaxSwingPct
            ? throw new ArgumentOutOfRangeException(nameof(swingPct), swingPct, $"Schwankung {swingPct} % liegt nicht zwischen 1 und {MaxSwingPct}.")
            : swingPct;

    // ================================================================================== name

    /// <exception cref="FormatException">Not a feature name (German message).</exception>
    public static FeatureDefinition Parse(string name)
        => TryParse(name, out var definition, out var error) ? definition : throw new FormatException(error);

    public static bool TryParse(string name, out FeatureDefinition definition) => TryParse(name, out definition, out _);

    /// <param name="error">German reason when it isn't one.</param>
    public static bool TryParse(string name, out FeatureDefinition definition, out string error)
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
                ("poc", 1, null) when VwapPeriodOf(args[0]) is { } period => Poc(period, timeframe),
                ("avwap", 1, null) when args[0] == "ath" => AnchoredVwapAth(timeframe),
                ("avwap", 2, null) when args[0] == "swinglow" => AnchoredVwapSwing(AvwapAnchor.SwingLow, Int(args[1]), timeframe),
                ("avwap", 2, null) when args[0] == "swinghigh" => AnchoredVwapSwing(AvwapAnchor.SwingHigh, Int(args[1]), timeframe),
                ("wavetrend", 2, "wt1") => WaveTrend(Int(args[0]), Int(args[1]), WaveTrendOutput.Wt1, timeframe),
                ("wavetrend", 2, "wt2") => WaveTrend(Int(args[0]), Int(args[1]), WaveTrendOutput.Wt2, timeframe),
                _ => throw new FormatException($"„{name}“: unbekannter Indikator oder falsche Parameter/Ausgabe.")
            };

            if (match.Groups["lag"].Success)
            {
                definition = definition.WithLag(Int(match.Groups["lag"].Value));
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
        {
            definition = null!;
            error = ex.Message;
            return false;
        }

        error = string.Empty;
        return true;

        static int Int(string text) => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
    }

    private static VwapPeriod? VwapPeriodOf(string text) => text switch
    {
        "day" => Features.VwapPeriod.Day,
        "week" => Features.VwapPeriod.Week,
        "month" => Features.VwapPeriod.Month,
        _ => null
    };

    private string BuildName()
    {
        var kind = Kind == FeatureKind.AnchoredVwap ? "avwap" : Kind.ToString().ToLowerInvariant();
        var args = Kind switch
        {
            FeatureKind.Close => string.Empty,
            FeatureKind.Vwap or FeatureKind.Poc => $"({VwapPeriod!.Value.ToString().ToLowerInvariant()})",
            FeatureKind.AnchoredVwap => Anchor == AvwapAnchor.Ath
                ? "(ath)"
                : $"({Anchor!.Value.ToString().ToLowerInvariant()},{Periods[0].ToString(CultureInfo.InvariantCulture)})",
            _ => $"({string.Join(',', Periods.Select(p => p.ToString(CultureInfo.InvariantCulture)))})"
        };
        var lag = Lag > 0 ? $"[{Lag.ToString(CultureInfo.InvariantCulture)}]" : string.Empty;
        return $"{kind}{args}{(Output != null ? "." + Output : string.Empty)}@{Timeframe.Label()}{lag}";
    }

    private static int CheckPeriod(int period, int min)
    {
        if (period < min || period > MaxPeriod)
        {
            throw new ArgumentOutOfRangeException(nameof(period), period, $"Periode {period} liegt nicht zwischen {min} und {MaxPeriod}.");
        }

        return period;
    }

    [GeneratedRegex(@"^(?<kind>[a-z]+)(\((?<args>[a-z0-9]+(,[0-9]+)*)\))?(\.(?<out>[a-z0-9]+))?@(?<tf>[0-9]+[mhd])(\[(?<lag>[0-9]+)\])?$")]
    private static partial Regex NamePattern();

    // ================================================================================== equality

    public bool Equals(FeatureDefinition? other) => other is not null && Name == other.Name;

    public override bool Equals(object? obj) => Equals(obj as FeatureDefinition);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);

    public override string ToString() => Name;
}
