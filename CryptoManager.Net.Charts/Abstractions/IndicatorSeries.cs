namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// One line (or histogram-if-<see cref="IsHistogram"/>) drawn on the chart. <see cref="Pane"/> says which
/// pane it belongs to (see <see cref="ChartPane"/>); several series can share a pane (e.g. MACD line +
/// signal + histogram all in Macd), each independently toggle-able via the indicator menu.
/// </summary>
public record IndicatorSeries(
    string Key,
    string DisplayName,
    ChartPane Pane,
    string ColorHex,
    IReadOnlyList<(DateTime Time, double? Value)> Points,
    bool IsHistogram = false);
