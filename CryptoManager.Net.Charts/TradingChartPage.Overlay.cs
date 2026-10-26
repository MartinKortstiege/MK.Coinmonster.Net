using CryptoManager.Net.Charts.Abstractions;
using CryptoManager.Net.Charts.Overlays;
using LightweightCharts.Blazor.Charts;
using LightweightCharts.Blazor.Customization.Chart;
using LightweightCharts.Blazor.Customization.Enums;
using LightweightCharts.Blazor.Customization.Series;
using LightweightCharts.Blazor.DataItems;
using LightweightCharts.Blazor.Models;
using LightweightCharts.Blazor.Plugins;
using LightweightCharts.Blazor.Series;
using LightweightCharts.Blazor.Utilities;
using Microsoft.AspNetCore.Components;
using System.Drawing;

namespace CryptoManager.Net.Charts;

/// <summary>
/// Host-drawn overlay (<see cref="IChartOverlaySource"/>): price lines, time-bounded segments and markers,
/// e.g. CoinMonsterMaui's DCA-bot ladder and backtest cycles. See doc/Architeture/Feature DCA-Futures-Bot/
/// ARCHITEKTUR_DCA-Futures-Bot.md §7.3. Without an <see cref="Overlay"/> none of this creates anything on
/// the chart.
/// </summary>
public partial class TradingChartPage
{
    [Parameter]
    public IChartOverlaySource? Overlay { get; set; }

    private const string OverlayMarkerKey = "chart-overlay";

    /// <summary>Padding around a revealed range, as a share of its width - at least
    /// <see cref="RevealMinPaddingBars"/> bars, so even a one-bar range shows some context.</summary>
    private const double RevealPaddingFraction = 0.1;
    private const int RevealMinPaddingBars = 5;

    /// <summary>A reveal further back than this many bars would push a huge history into the chart (a year of
    /// 1m bars is 525 000) - it's refused instead; the caller should switch to a coarser interval.</summary>
    private const int RevealMaxBars = 20_000;

    private IChartOverlaySource? _subscribedOverlay;

    /// <summary>What the chart currently shows, diffed against on every apply - only an actual difference (or
    /// different bars underneath, see <see cref="_appliedOverlayBarsKey"/>) touches the chart at all.</summary>
    private ChartOverlay _appliedOverlay = ChartOverlay.Empty;
    private string? _appliedOverlayBarsKey;

    private readonly Dictionary<string, IPriceLine<long>> _overlayPriceLines = new(StringComparer.Ordinal);

    /// <summary>Line series per style, reused by lane index (see <see cref="OverlayLane"/>) - a lane that's no
    /// longer needed is emptied, not removed, so the next update can fill it again.</summary>
    private readonly Dictionary<OverlayLineStyle, List<ISeriesApi<long, LineStyleOptions>>> _overlayLaneSeries = new();

    private bool _applyingOverlay;
    private bool _overlayApplyPending;

    protected override void OnParametersSet()
    {
        base.OnParametersSet();

        // Only a different source instance matters - the parent re-rendering for any other reason (e.g. its
        // own reaction to SymbolChanged) must not cause an apply, or the two could keep triggering each other.
        if (!ReferenceEquals(Overlay, _subscribedOverlay))
        {
            SubscribeOverlay(Overlay);
            SafeInvoke(ApplyOverlayAsync);
        }
    }

    private void SubscribeOverlay(IChartOverlaySource? source)
    {
        if (_subscribedOverlay != null)
        {
            _subscribedOverlay.Changed -= OnOverlayChanged;
        }

        _subscribedOverlay = source;

        if (_subscribedOverlay != null)
        {
            _subscribedOverlay.Changed += OnOverlayChanged;
        }
    }

    /// <summary>May fire on any thread (a backtest finishing, a live bot event) - marshalled like the live
    /// ticker callbacks.</summary>
    private void OnOverlayChanged() => SafeInvoke(ApplyOverlayAsync);

    /// <summary>
    /// Serialized: a Changed arriving while an apply is still awaiting the chart doesn't start a second,
    /// interleaved apply - it marks one more pass, which then picks up the latest <see cref="IChartOverlaySource.Current"/>.
    /// Everything here runs on the component's sync context, so the two flags need no lock. Never renders
    /// the component, so nothing here can feed back into OnParametersSet.
    /// </summary>
    private async Task ApplyOverlayAsync()
    {
        if (_applyingOverlay)
        {
            _overlayApplyPending = true;
            return;
        }

        _applyingOverlay = true;
        try
        {
            do
            {
                _overlayApplyPending = false;
                await ApplyOverlayCoreAsync();
            }
            while (_overlayApplyPending && !_disposed);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TradingChartPage] Applying chart overlay failed: {ex}");
        }
        finally
        {
            _applyingOverlay = false;
        }
    }

    private async Task ApplyOverlayCoreAsync()
    {
        // Before InitMainChartAsync there's nothing to draw on - it pushes all data (and so this) once ready.
        if (_mainChart == null || _candleSeries == null || _disposed)
        {
            return;
        }

        var next = Overlay?.Current ?? ChartOverlay.Empty;
        if (next.Symbol != null && next.Symbol != SelectedSymbol)
        {
            next = ChartOverlay.Empty;
        }

        var barsKey = OverlayBarsKey();
        var barsChanged = barsKey != _appliedOverlayBarsKey;
        var diff = ChartOverlayDiff.Compute(_appliedOverlay, next);

        if (diff.PriceLinesChanged)
        {
            await ApplyOverlayPriceLinesAsync(diff);
        }

        var hasTimedItems = next.Segments.Count > 0 || next.Markers.Count > 0
            || _appliedOverlay.Segments.Count > 0 || _appliedOverlay.Markers.Count > 0;

        if (hasTimedItems && (diff.SegmentsChanged || diff.MarkersChanged || barsChanged))
        {
            var layout = OverlayLayout.Build(next, _candles.Select(x => x.OpenTime).ToArray(), SelectedInterval);

            if (diff.SegmentsChanged || barsChanged)
            {
                await ApplyOverlayLanesAsync(layout.Lanes);
            }

            // Segment labels are markers too, so a segment change re-sets them as well.
            await ApplyOverlayMarkersAsync(layout.Markers);
        }

        _appliedOverlay = next;
        _appliedOverlayBarsKey = barsKey;
    }

    /// <summary>Identifies the loaded bars well enough to know whether segments/markers need snapping again:
    /// every reload/history load/reconcile changes the interval, the first/last bar or the count.</summary>
    private string OverlayBarsKey() => _candles.Count == 0
        ? $"{SelectedInterval.Ticks}|empty"
        : $"{SelectedInterval.Ticks}|{_candles.Count}|{_candles[0].OpenTime.Ticks}|{_candles[^1].OpenTime.Ticks}";

    /// <summary>Same keep-and-move approach as <see cref="ApplyOrderLevelAsync"/>: an updated key moves its
    /// existing line (IPriceLine.ApplyOptions) instead of flickering via remove-then-add.</summary>
    private async Task ApplyOverlayPriceLinesAsync(ChartOverlayDiff diff)
    {
        foreach (var key in diff.RemovedPriceLineKeys)
        {
            if (_overlayPriceLines.Remove(key, out var line))
            {
                await _candleSeries!.RemovePriceLine(line);
            }
        }

        foreach (var line in diff.UpdatedPriceLines.Concat(diff.AddedPriceLines))
        {
            var options = ToPriceLineOptions(line);
            if (_overlayPriceLines.TryGetValue(line.Key, out var existing))
            {
                await existing.ApplyOptions(options);
            }
            else
            {
                _overlayPriceLines[line.Key] = await _candleSeries!.CreatePriceLine(options);
            }
        }
    }

    private static PriceLineOptions ToPriceLineOptions(OverlayPriceLine line)
    {
        var color = ParseColor(line.ColorHex);
        return new PriceLineOptions
        {
            Price = (double)line.Price,
            Color = color,
            LineWidth = 1,
            LineStyle = ToLineStyle(line.Style),
            LineVisible = true,
            AxisLabelVisible = line.AxisLabel,
            AxisLabelColor = color,
            AxisLabelTextColor = Color.White,
            Title = line.Title
        };
    }

    /// <summary>
    /// One line series per lane, not one per segment (ChartV4's TradingView levels) - a backtest can have
    /// hundreds of cycles, and lanes keep the series count at "most segments of one style at the same time".
    /// Each lane is filled with SetData as a whole; the lane's points already carry the hidden end points
    /// that keep its segments apart (see <see cref="OverlayLanePoint"/>).
    /// </summary>
    private async Task ApplyOverlayLanesAsync(IReadOnlyList<OverlayLane> lanes)
    {
        foreach (var style in Enum.GetValues<OverlayLineStyle>())
        {
            var styleLanes = lanes.Where(x => x.Style == style).OrderBy(x => x.Index).ToArray();
            if (!_overlayLaneSeries.TryGetValue(style, out var pool))
            {
                if (styleLanes.Length == 0)
                {
                    continue;
                }

                pool = [];
                _overlayLaneSeries[style] = pool;
            }

            for (var i = 0; i < Math.Max(pool.Count, styleLanes.Length); i++)
            {
                if (i == pool.Count)
                {
                    pool.Add(await _mainChart!.AddLineSeries(CreateLaneSeriesOptions(style), 0));
                }

                var points = i < styleLanes.Length ? styleLanes[i].Points : [];
                await pool[i].SetData(points.Select(p =>
                {
                    var color = ParseColor(p.ColorHex);
                    return new LineData<long>
                    {
                        Time = p.Time.ToUnix(),
                        Value = (double)p.Price,
                        Color = p.Visible ? color : Color.FromArgb(0, color)
                    };
                }));
            }
        }
    }

    private static LineStyleOptions CreateLaneSeriesOptions(OverlayLineStyle style) => new()
    {
        Color = Color.Gray,
        LineWidth = 1,
        LineStyle = ToLineStyle(style),
        PointMarkersVisible = false,
        CrosshairMarkerVisible = false,
        LastPriceAnimation = LastPriceAnimationMode.Disabled,
        // Same reasoning as ChartV4's TradingView levels: without these every lane adds its own full-width
        // "last price" line plus an axis tag, burying the real price-scale labels.
        PriceLineVisible = false,
        LastValueVisible = false
    };

    /// <summary>The overlay's own plugin on the candle series, under its own key in
    /// <see cref="_labelMarkerPlugins"/> like the OrderPanel's SL/TP labels - created on first use only.</summary>
    private async Task ApplyOverlayMarkersAsync(IReadOnlyList<OverlayMarkerPlacement> markers)
    {
        if (!_labelMarkerPlugins.TryGetValue(OverlayMarkerKey, out var plugin))
        {
            if (markers.Count == 0)
            {
                return;
            }

            plugin = await _candleSeries!.CreateSeriesMarkers(Array.Empty<SeriesMarkerPrice<long>>(), new SeriesMarkersOptions());
            _labelMarkerPlugins[OverlayMarkerKey] = plugin;
        }

        await plugin.SetMarkers(markers
            .Select((m, index) => new SeriesMarkerPrice<long>
            {
                Time = m.Time.ToUnix(),
                Price = (double)m.Price,
                // AtPriceMiddle draws the text BELOW the anchor (seen live) - a segment label belongs above
                // its line, so labels use AtPriceTop; shape markers stay centred on their price.
                Position = m.TextOnly ? SeriesMarkerPricePosition.AtPriceTop : SeriesMarkerPricePosition.AtPriceMiddle,
                Shape = m.Shape switch
                {
                    OverlayMarkerShape.Square => SeriesMarkerShape.Square,
                    OverlayMarkerShape.ArrowUp => SeriesMarkerShape.ArrowUp,
                    OverlayMarkerShape.ArrowDown => SeriesMarkerShape.ArrowDown,
                    _ => SeriesMarkerShape.Circle
                },
                // Size 0 = text only, the same trick the indicator/SL-TP labels use.
                Size = m.TextOnly ? 0 : 1,
                Color = ParseColor(m.ColorHex),
                Id = $"{OverlayMarkerKey}-{index}",
                // Never null - the JS renderer crashes the whole chart on a null marker text.
                Text = m.Text
            })
            .ToArray());
    }

    private static LineStyle ToLineStyle(OverlayLineStyle style) => style switch
    {
        OverlayLineStyle.Dashed => LineStyle.Dashed,
        OverlayLineStyle.Dotted => LineStyle.Dotted,
        _ => LineStyle.Solid
    };

    /// <summary>
    /// Scrolls/zooms the chart to [<paramref name="from"/>, <paramref name="to"/>] plus some padding, loading
    /// older history first if the range starts before the loaded bars (same reload as panning to the left
    /// edge, see <see cref="CheckLoadMoreHistoryAsync"/>). Returns false - and leaves the view as it was - when
    /// nothing could be shown: no data yet, the range lies more than <see cref="RevealMaxBars"/> bars back at
    /// the current interval, or the data provider has no bars for it. Also false when the range has more bars than
    /// fit into the chart's width - the view then shows the range's end.
    /// </summary>
    public async Task<bool> RevealRangeAsync(DateTime from, DateTime to)
    {
        var revealed = false;
        await InvokeAsync(async () => revealed = await RevealRangeCoreAsync(from, to));
        return revealed;
    }

    private async Task<bool> RevealRangeCoreAsync(DateTime from, DateTime to)
    {
        // Mid symbol/interval switch the loaded bars are about to be replaced - nothing sensible to reveal yet.
        if (_mainTimeScale == null || SelectedSymbol == null || _candles.Count == 0 || _isLoadingSymbol || _disposed)
        {
            return false;
        }

        if (to < from)
        {
            (from, to) = (to, from);
        }

        // Saturating: from − padding threw for DateTime.MinValue-ish input (seen live: a stored backtest without data
        // reported 01.01.0001 and the ArgumentOutOfRangeException froze the host page). Such a range is then simply
        // too far back and nothing is revealed.
        var padding = TimeSpan.FromTicks(Math.Max((long)((to - from).Ticks * RevealPaddingFraction), SelectedInterval.Ticks * RevealMinPaddingBars));
        var viewFrom = from.Ticks > padding.Ticks ? from - padding : DateTime.MinValue;
        var viewTo = DateTime.MaxValue.Ticks - to.Ticks > padding.Ticks ? to + padding : DateTime.MaxValue;

        var previousRange = await _mainTimeScale.GetVisibleRange();
        var earliestLoaded = _candles.Min(x => x.OpenTime);
        if (viewFrom < earliestLoaded && !_noMoreHistoryAvailable && !_isLoadingMoreHistory)
        {
            if ((DateTime.UtcNow - viewFrom).Ticks / SelectedInterval.Ticks > RevealMaxBars)
            {
                return false;
            }

            _isLoadingMoreHistory = true;
            StateHasChanged();
            try
            {
                var generation = _reloadGeneration;
                var reloaded = await DataProvider.GetCandlesAsync(SelectedSymbol, SelectedInterval, viewFrom);
                if (generation != _reloadGeneration)
                {
                    return false;
                }

                if (reloaded.Count > 0 && reloaded.Min(x => x.OpenTime) < earliestLoaded)
                {
                    _candles = reloaded;
                    await PushAllDataAsync();
                    await EnsureLiveCandleSubscriptionAsync();
                }
            }
            finally
            {
                _isLoadingMoreHistory = false;
                StateHasChanged();
            }
        }

        // The provider can have less history than asked for (seen live: CoinMonsterMaui's server returns only
        // the newest 1000 bars for a start 30 days back) - a range entirely outside the loaded bars made
        // lightweight-charts zoom onto the first two bars instead. Keep the previous view then (restored, since
        // older bars may just have been prepended - same as CheckLoadMoreHistoryAsync).
        if (to < _candles.Min(x => x.OpenTime) || from >= _candles.Max(x => x.OpenTime) + SelectedInterval)
        {
            if (previousRange != null)
            {
                await _mainTimeScale.SetVisibleRange(previousRange);
            }

            return false;
        }

        await _mainTimeScale.SetVisibleRange(new TimeRange { FromTime = viewFrom, ToTime = viewTo });

        // lightweight-charts keeps a minimum bar spacing: a range with more bars than the chart is wide (seen live: a
        // five-year backtest on 4h) shows only its end. Reported as not revealed, so the host can suggest a coarser
        // interval; the view keeps showing that end.
        var shown = await _mainTimeScale.GetVisibleRange();
        return shown == null || shown.FromTime <= from;
    }
}
