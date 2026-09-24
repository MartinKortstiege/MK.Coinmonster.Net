namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// One line (or histogram-if-<see cref="IsHistogram"/>) drawn on the chart. <see cref="Pane"/> says which
/// pane it belongs to (see <see cref="ChartPane"/>); several series can share a pane (e.g. MACD line +
/// signal + histogram all in Macd), each independently toggle-able via the indicator menu.
/// </summary>
/// <remarks>
/// Everything below the positional parameters is optional and defaults to exactly how a plain series
/// rendered before these existed - the local DEMA/VWAP/MACD/RSI providers never set any of it. They exist
/// for indicators whose look is dictated by an external source rather than chosen here (TradingView
/// scripts, see CoinMonsterMaui.Net's AppTradingViewChartIndicators): a filled wave around zero, a colour
/// per bar, signal dots, and one menu entry switching a whole group of series at once.
/// </remarks>
public record IndicatorSeries(
    string Key,
    string DisplayName,
    ChartPane Pane,
    string ColorHex,
    IReadOnlyList<(DateTime Time, double? Value)> Points,
    bool IsHistogram = false)
{
    /// <summary>Line or filled-around-a-baseline - ignored when <see cref="IsHistogram"/> is set.</summary>
    public IndicatorSeriesStyle Style { get; init; } = IndicatorSeriesStyle.Line;

    /// <summary>Optional per-point colour, same index as <see cref="Points"/>; null entries (or a null
    /// list) fall back to <see cref="ColorHex"/>. Hex as "#RRGGBB" or "#RRGGBBAA".</summary>
    public IReadOnlyList<string?>? PointColorsHex { get; init; }

    public int LineWidth { get; init; } = 1;

    /// <summary>False keeps the series itself invisible - useful as a host for <see cref="Markers"/> that
    /// should not draw a line of their own.</summary>
    public bool LineVisible { get; init; } = true;

    /// <summary>Only for <see cref="IndicatorSeriesStyle.Baseline"/>: fill opacity (0-1, relative to the
    /// colour's own alpha) right at the line vs. right at the baseline.</summary>
    public double FillOpacityNearLine { get; init; } = 0.55;

    public double FillOpacityNearBase { get; init; } = 0.12;

    /// <summary>Only for <see cref="IndicatorSeriesStyle.Baseline"/>: the value the fill runs toward.</summary>
    public double BaseValue { get; init; }

    /// <summary>Whether TradingChartPage floats <see cref="DisplayName"/> next to the series' last point.</summary>
    public bool ShowLabel { get; init; } = true;

    /// <summary>Dotted horizontal guides drawn on this series' pane (e.g. +/-45), created once with the series.</summary>
    public IReadOnlyList<double> ReferenceLines { get; init; } = [];

    /// <summary>Signal dots/arrows attached to this series - see <see cref="IndicatorMarker"/>.</summary>
    public IReadOnlyList<IndicatorMarker> Markers { get; init; } = [];

    /// <summary>
    /// When set, this series does not get a menu entry of its own - it is shown/hidden together with every
    /// other series carrying the same <see cref="IndicatorToggle.Key"/>, under one entry. Null keeps the
    /// default one-entry-per-series behaviour.
    /// </summary>
    public IndicatorToggle? Toggle { get; init; }
}

public enum IndicatorSeriesStyle
{
    Line,

    /// <summary>Filled toward <see cref="IndicatorSeries.BaseValue"/> from both sides - the right shape for
    /// an oscillator swinging around zero (a plain area would fill down to the bottom of the pane instead).</summary>
    Baseline
}

/// <summary>One menu entry standing for a whole group of series - see <see cref="IndicatorSeries.Toggle"/>.</summary>
public record IndicatorToggle(string Key, string DisplayName, string Group);
