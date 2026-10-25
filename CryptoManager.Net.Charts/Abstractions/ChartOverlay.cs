namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// Lets a host draw its own lines/segments/markers onto <c>TradingChartPage</c> from the outside (e.g. the
/// DCA-bot panel's order ladder or a backtest's cycles) without the chart knowing what they mean. The chart
/// re-reads <see cref="Current"/> whenever <see cref="Changed"/> fires and only touches what actually differs
/// from what it drew last (see <see cref="Overlays.ChartOverlayDiff"/>). <see cref="Changed"/> may be raised
/// from any thread - the chart marshals onto its own sync context itself.
/// </summary>
public interface IChartOverlaySource
{
    ChartOverlay Current { get; }

    event Action? Changed;
}

/// <summary>
/// One complete snapshot of everything an <see cref="IChartOverlaySource"/> wants drawn - always replaced as
/// a whole, never mutated, so the chart can diff the previous snapshot against the new one.
/// </summary>
public sealed record ChartOverlay(
    IReadOnlyList<OverlayPriceLine> PriceLines,
    IReadOnlyList<OverlaySegment> Segments,
    IReadOnlyList<OverlayMarker> Markers)
{
    public static ChartOverlay Empty { get; } = new([], [], []);

    /// <summary>
    /// The symbol this overlay was computed for; null draws it on whatever symbol is shown. Set it whenever
    /// the prices belong to one symbol - the chart then draws nothing while it shows a different one, so a
    /// ladder computed for BTC never lands on (and rescales) an ETH chart during a symbol switch.
    /// </summary>
    public string? Symbol { get; init; }
}

/// <summary>A full-width horizontal line on the candle series (lightweight-charts price line) - identified by
/// <see cref="Key"/>, so a changed price moves the existing line instead of redrawing it.</summary>
public sealed record OverlayPriceLine(string Key, decimal Price, string ColorHex, OverlayLineStyle Style, string Title, bool AxisLabel);

/// <summary>A horizontal line limited to [<see cref="From"/>, <see cref="To"/>] - both snapped to the loaded
/// bars. <see cref="Label"/> is drawn as text above the middle of the segment.</summary>
public sealed record OverlaySegment(string Key, DateTime From, DateTime To, decimal Price, string ColorHex, OverlayLineStyle Style, string? Label);

/// <summary>A marker at an exact price on the candle series, optionally with text. Markers carry no key: the
/// chart replaces the whole marker set whenever any of them changes.</summary>
public sealed record OverlayMarker(DateTime Time, decimal Price, OverlayMarkerShape Shape, string ColorHex, string? Text);

public enum OverlayLineStyle
{
    Solid,
    Dashed,
    Dotted
}

public enum OverlayMarkerShape
{
    Circle,
    Square,
    ArrowUp,
    ArrowDown
}
