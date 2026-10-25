namespace CryptoManager.Net.Charts.Abstractions;

public enum ChartDisplayType
{
    Candlestick,
    Line,
    HeikinAshi
}

/// <summary>
/// Mutable so ChartToolbar's checkboxes/menu can bind straight to it; TradingChartPage owns the instance
/// and reacts to <c>SettingsChanged</c> to push the corresponding series visibility/pane-height changes to
/// the chart (see TradingChartPage.ApplyDisplaySettingsAsync).
/// </summary>
public class ChartDisplaySettings
{
    public ChartDisplayType ChartType { get; set; } = ChartDisplayType.Candlestick;

    /// <summary>Global on/off for every indicator/check's floating name label (see
    /// TradingChartPage.SetLabelMarkerAsync) - independent of whether the series/line itself is shown.</summary>
    public bool ShowIndicatorLabels { get; set; } = true;

    /// <summary>
    /// Per-series (not per-group/pane) hide list, keyed by <see cref="IndicatorSeries.Key"/> or a check's
    /// own <see cref="CheckSeries.DisplayName"/> - a key absent from this set is visible (default-on), so a
    /// brand new indicator/check the provider starts returning later shows up visible without needing this
    /// set updated. Granular per-series toggling (e.g. "RSI 7" independently of "RSI 14") replaced the
    /// earlier fixed ShowOverlayIndicators/ShowVwap/ShowMacd/ShowRsi/ShowChecks group booleans.
    /// </summary>
    public HashSet<string> HiddenSeriesKeys { get; set; } = [];

    public bool IsSeriesVisible(string key) => !HiddenSeriesKeys.Contains(key);

    public void SetSeriesVisible(string key, bool visible)
    {
        if (visible)
        {
            HiddenSeriesKeys.Remove(key);
        }
        else
        {
            HiddenSeriesKeys.Add(key);
        }
    }

    /// <summary>
    /// Each pane's height as a fraction (0-1, summing to ~1 across all four panes) of the chart's total
    /// height, keyed by <see cref="ChartPane"/>'s own name ("Overlay"/"Macd"/"Rsi"/"Checks") - captured from
    /// whatever the user last manually dragged the pane separators to (see
    /// TradingChartPage.CapturePaneHeightsIfChangedAsync), NOT derived/computed. Empty means "no manual
    /// resize has ever been captured yet" - ApplyProportionalPaneHeightsAsync falls back to its own 50/50
    /// automatic split in that case, exactly like before this existed.
    /// </summary>
    public Dictionary<string, double> PaneHeightFractions { get; set; } = [];

    /// <summary>
    /// Width, in CSS pixels, of the watchlist column - captured from the drag handle between the chart and
    /// the watchlist (see TradingChartPage.OnWatchlistResizedAsync), the same "read back whatever the user
    /// last dragged it to" approach as <see cref="PaneHeightFractions"/>. A pixel width rather than a
    /// fraction of the container, unlike the pane heights, since the watchlist's natural sizing unit is "wide
    /// enough to read N characters of a symbol", not "a share of the available space" - it shouldn't visibly
    /// change just because the window was resized.
    /// </summary>
    public double WatchlistWidthPx { get; set; } = 300;

    /// <summary>
    /// Height, in CSS pixels, of the symbol info panel below the watchlist list (see
    /// TradingChartPage.OnInfoPanelResizedAsync) - captured from its own drag handle the same way
    /// <see cref="WatchlistWidthPx"/> is. 0 collapses the panel entirely; the handle stays visible/draggable
    /// even then so it can always be dragged back open.
    /// </summary>
    public double WatchlistInfoPanelHeightPx { get; set; } = 260;

    /// <summary>Whether the order-entry panel (ChartToolbar's "Trade" button) is currently shown between the
    /// chart and the watchlist - see doc/Feature Orderpanel/README.md. Fixed 346px width per that spec, so
    /// unlike the watchlist column/info panel there's no separate width setting to persist here.</summary>
    public bool ShowOrderPanel { get; set; }

    /// <summary>Whether the watchlist column (and its drag handle) is collapsed away - only honoured when the
    /// host sets TradingChartPage.WatchlistCollapsible, see there.</summary>
    public bool WatchlistCollapsed { get; set; }
}
