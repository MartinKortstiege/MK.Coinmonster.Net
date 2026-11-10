using CryptoManager.Net.Charts.Abstractions;
using CryptoManager.Net.Charts.OrderPanel;
using CryptoManager.Net.Trading.Abstractions;
using LightweightCharts.Blazor.Charts;
using LightweightCharts.Blazor.Customization;
using LightweightCharts.Blazor.Customization.Chart;
using LightweightCharts.Blazor.Customization.Enums;
using LightweightCharts.Blazor.Customization.Series;
using LightweightCharts.Blazor.DataItems;
using LightweightCharts.Blazor.Models;
using LightweightCharts.Blazor.Plugins;
using LightweightCharts.Blazor.Series;
using LightweightCharts.Blazor.Utilities;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Drawing;

namespace CryptoManager.Net.Charts;

/// <summary>
/// TradingView-style chart+watchlist page, shared between CryptoManager.Net.UI and CryptoSeeker.Net (see
/// the two apps' respective ChartAdapters for how each wires up <see cref="DataProvider"/>/
/// <see cref="WatchlistProvider"/>/<see cref="IndicatorProvider"/>). Candle, MACD, RSI and Checks all live
/// as native panes of a SINGLE LightweightCharts.Blazor chart (see <see cref="ChartPane"/>) - like
/// TradingView itself, and like CryptoSeeker.Net's ChartV4.razor.cs proof of concept this was generalized
/// from after its own Candle/MACD/RSI pane merge. Zoom/pan/crosshair sync between panes is native to the
/// library since they belong to one chart - there's no second ChartComponent/manual sync code to maintain.
/// </summary>
public partial class TradingChartPage : IAsyncDisposable
{
    public static readonly TimeSpan[] DefaultIntervals =
    [
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromHours(1),
        TimeSpan.FromHours(4),
        TimeSpan.FromDays(1)
    ];

    private const int DefaultCandleCount = 300;
    private const double LoadMoreThresholdBars = 10;

    [Parameter, EditorRequired]
    public IChartDataProvider DataProvider { get; set; } = null!;

    [Parameter, EditorRequired]
    public IWatchlistProvider WatchlistProvider { get; set; } = null!;

    [Parameter]
    public IIndicatorDataProvider? IndicatorProvider { get; set; }

    [Parameter]
    public string? InitialSymbol { get; set; }

    [Parameter]
    public IChartSettingsStore? SettingsStore { get; set; }

    /// <summary>Optional - a host with no trading backend (CryptoManager.Net.UI, CryptoSeeker.Net today)
    /// simply doesn't pass one. OrderPanel shows an explanatory "nicht verfügbar" state instead of a submit
    /// button when this is null. See ITradingClient's own doc comment for why this lives in the tiny
    /// Trading.Abstractions assembly rather than the full CryptoManager.Net.Trading one.</summary>
    [Parameter]
    public ITradingClient? TradingClient { get; set; }

    /// <summary>Optional - persists OrderPanel's risk rules/field layout across app restarts (see
    /// IOrderPanelSettingsStore's own doc comment for why this is a SEPARATE store from SettingsStore
    /// above - different lifetime, chart settings and order-panel settings are unrelated concerns that just
    /// happen to both be "settings"). Null shows OrderPanel's built-in RuleSet/OrderPanelFieldLayout
    /// defaults every time, same graceful-fallback shape as SettingsStore.</summary>
    [Parameter]
    public IOrderPanelSettingsStore? OrderPanelSettingsStore { get; set; }

    /// <summary>
    /// Optional: raised whenever IIndicatorBackgroundStatus's own status text changes (null/empty = nothing
    /// in progress). Lets a host surface this in its own app-level UI (e.g. CoinMonsterMaui.Net's bottom
    /// status bar in MainLayout.razor, which isn't a parent/child of this component) instead of this
    /// component rendering it inline itself.
    /// </summary>
    [Parameter]
    public EventCallback<string?> StatusChanged { get; set; }

    /// <summary>Optional host panel on the right, placed like the OrderPanel (between chart and watchlist) -
    /// e.g. CoinMonsterMaui's DCA-bot panel on /bots. Null renders nothing there.</summary>
    [Parameter]
    public RenderFragment? SidePanel { get; set; }

    /// <summary>
    /// Raised when the chart's symbol changes from inside the chart (toolbar search, watchlist click) and
    /// once after the initial symbol is chosen, so a host panel can follow it. The other direction is
    /// <see cref="SelectSymbolAsync"/>, which deliberately does not raise this again - no ping-pong.
    /// </summary>
    [Parameter]
    public EventCallback<string> SymbolChanged { get; set; }

    /// <summary>When set, ChartToolbar shows a button that collapses the watchlist column (persisted in
    /// <see cref="ChartDisplaySettings.WatchlistCollapsed"/>) - for hosts that need the width for a
    /// <see cref="SidePanel"/>. Off by default, so existing hosts keep their always-visible watchlist.</summary>
    [Parameter]
    public bool WatchlistCollapsible { get; set; }

    [Inject]
    private IJSRuntime JsRuntime { get; set; } = null!;

    private readonly string _chartContainerId = $"tcp-chart-{Guid.NewGuid():N}";
    private readonly string _watchlistResizeHandleId = $"tcp-watchlist-handle-{Guid.NewGuid():N}";
    private readonly string _watchlistContainerId = $"tcp-watchlist-{Guid.NewGuid():N}";
    private readonly string _infoPanelResizeHandleId = $"tcp-infopanel-handle-{Guid.NewGuid():N}";
    private readonly string _infoPanelContainerId = $"tcp-infopanel-{Guid.NewGuid():N}";
    private IJSObjectReference? _interopModule;
    private DotNetObjectReference<TradingChartPage>? _dotNetRef;
    private bool _applyingPaneHeights;

    /// <summary>A pane was created or removed since the last <see cref="ApplyProportionalPaneHeightsAsync"/>. The
    /// height poll must not capture that interim layout as a manual resize - seen live: the TradingView pane arriving
    /// in the background after a start replaced the user's saved proportions with lightweight-charts' default split.</summary>
    private bool _paneLayoutPending;
    private bool _disposed;

    /// <summary>Enough for the symbol column's own 9-character minimum (see WatchlistPanel.razor's
    /// "min-width:9ch" on that column) plus the icon and the Last/Chg/Chg% columns next to it without any of
    /// them clipping.</summary>
    private const double MinWatchlistWidthPx = 260;
    private const double MaxWatchlistWidthPx = 600;

    /// <summary>0 lets the info panel collapse away entirely - its drag handle stays visible/draggable even
    /// then, so it can always be pulled back open.</summary>
    private const double MinInfoPanelHeightPx = 0;
    private const double MaxInfoPanelHeightPx = 500;

    private IReadOnlyList<TimeSpan> Intervals => DefaultIntervals;

    private string? SelectedSymbol { get; set; }

    private TimeSpan SelectedInterval { get; set; } = TimeSpan.FromHours(4);

    private readonly ChartDisplaySettings _settings = new();

    private IReadOnlyList<WatchlistItem> _watchlistItems = [];
    private IReadOnlyList<ChartCandle> _candles = [];
    private bool _heikinAshiAvailable;

    private ChartComponent? _mainChart;
    private bool _initMainChart;

    private ChartComponent? mainChart
    {
        get => _mainChart;
        set
        {
            if (_mainChart == value) return;
            _mainChart = value;
            _initMainChart = true;
            StateHasChanged();
        }
    }

    private ITimeScaleApi<long>? _mainTimeScale;

    private ISeriesApi<long, CandlestickStyleOptions>? _candleSeries;
    private ISeriesApi<long, LineStyleOptions>? _lineSeries;
    private ISeriesApi<long, HistogramStyleOptions>? _volumeSeries;
    private readonly Dictionary<string, ISeriesApi<long, LineStyleOptions>> _lineIndicatorSeries = new();
    private readonly Dictionary<string, ISeriesApi<long, HistogramStyleOptions>> _histogramIndicatorSeries = new();
    private readonly Dictionary<string, ISeriesApi<long, BaselineStyleOptions>> _baselineIndicatorSeries = new();
    private readonly Dictionary<string, ChartPane> _seriesPanes = new();

    /// <summary>Series key -> the <see cref="IndicatorToggle.Key"/> its visibility follows, only for series
    /// that carry a <see cref="IndicatorSeries.Toggle"/> - see <see cref="IsSeriesKeyVisible"/>.</summary>
    private readonly Dictionary<string, string> _seriesToggleKeys = new();

    /// <summary>Signal markers (<see cref="IndicatorSeries.Markers"/>) per series key - separate from
    /// <see cref="_labelMarkerPlugins"/> so a series can carry both its signal dots and its name label.</summary>
    private readonly Dictionary<string, ISeriesMarkersPluginApi<long>> _indicatorMarkerPlugins = new();
    private readonly Dictionary<string, ISeriesApi<long, LineStyleOptions>> _checkSeries = new();

    /// <summary>
    /// One "series markers" plugin per line/check series, used to float a small text label right at the
    /// series' last point instead of lightweight-charts' built-in axis badge (SeriesOptionsCommon.Title +
    /// LastValueVisible) - that badge sits in the price-scale gutter, not in the plot area next to the line
    /// itself, which is specifically what was asked for (and to have NOTHING shown on the scale at all).
    /// </summary>
    private readonly Dictionary<string, ISeriesMarkersPluginApi<long>> _labelMarkerPlugins = new();
    private bool _rsiReferenceLinesAdded;

    /// <summary>Top-to-bottom order the panes are shown in - the Wellenanker (TradingView) above the Checks,
    /// which stay at the very bottom. Independent of <see cref="ChartPane"/>'s numeric values, which are
    /// just identities, not positions.</summary>
    private static readonly ChartPane[] PaneDisplayOrder =
        [ChartPane.Overlay, ChartPane.Macd, ChartPane.Rsi, ChartPane.TradingView, ChartPane.Checks];

    /// <summary>
    /// The panes that exist right now, in their actual lightweight-charts order - index in this list IS the
    /// pane index to pass to the library. Needed because panes come and go: one is only created once a
    /// series on it is visible, and removed again once none is (see <see cref="RemoveHiddenPanesAsync"/>),
    /// so a pane's position shifts with whatever exists above it. The candle pane is always index 0.
    /// </summary>
    private readonly List<ChartPane> _paneOrder = [ChartPane.Overlay];

    /// <summary>OrderPanel's current SL/TP, drawn on the main candle series - see OnOrderPanelLevelsChanged.
    /// Kept (rather than recreated every update) so a later change just moves the existing line/label
    /// (IPriceLine.ApplyOptions) instead of flickering via remove-then-add.</summary>
    private IPriceLine<long>? _slPriceLine;
    private IPriceLine<long>? _tpPriceLine;
    private const string OrderPanelSlMarkerKey = "orderpanel-sl";
    private const string OrderPanelTpMarkerKey = "orderpanel-tp";

    private PeriodicTimer? _paneHeightPollTimer;

    private bool _isLoadingMoreHistory;
    private bool _noMoreHistoryAvailable;
    private bool _isLoadingNewerData;
    private bool _isRefreshing;

    private IDisposable? _liveTickerSubscription;

    /// <summary>Counts the live subscriptions - a tick of an older one (still queued or polled after the switch) is
    /// dropped instead of landing in the new symbol's candle.</summary>
    private int _liveGeneration;

    private string? _liveSymbol;
    private TimeSpan _liveInterval;
    private DateTime _liveCandleOpenTime;
    private double _liveOpen;
    private double _liveHigh;
    private double _liveLow;
    private double _liveClose;

    private readonly Dictionary<string, WatchlistItem> _watchlistBySymbol = new();
    private PeriodicTimer? _watchlistRefreshTimer;

    /// <summary>Backs SymbolInfoPanel below the watchlist list - null while nothing's selected yet, or once
    /// selected, whatever the last watchlist refresh knows about that symbol (so its price/change stay live
    /// alongside the rest of the watchlist, not just a one-time snapshot from when it was first selected).</summary>
    private WatchlistItem? SelectedWatchlistItem =>
        SelectedSymbol != null && _watchlistBySymbol.TryGetValue(SelectedSymbol, out var item) ? item : null;

    /// <summary>True while ReloadDataAsync is fetching a freshly selected symbol/interval from the server -
    /// drives the full-overlay spinner in TradingChartPage.razor and, via <see cref="_symbolLoadStatus"/>,
    /// the status bar text (see <see cref="StatusChanged"/>).</summary>
    private bool _isLoadingSymbol;

    /// <summary>"Lade BTCUSDT..." while a symbol switch is in flight, else null - takes priority over
    /// <see cref="_indicatorBackgroundStatus"/> in <see cref="PublishStatusAsync"/> since a fresh symbol
    /// still loading is more relevant to the user than a background VWAP calc left over from the PREVIOUS
    /// symbol.</summary>
    private string? _symbolLoadStatus;

    /// <summary>Last status text IIndicatorBackgroundStatus reported - tracked separately from
    /// <see cref="_symbolLoadStatus"/> so the two sources can be combined in <see cref="PublishStatusAsync"/>
    /// instead of one silently overwriting the other.</summary>
    private string? _indicatorBackgroundStatus;

    private Task PublishStatusAsync() => StatusChanged.InvokeAsync(_symbolLoadStatus ?? _indicatorBackgroundStatus);

    /// <summary>Forwards IIndicatorBackgroundStatus's status text to whoever's listening via
    /// <see cref="StatusChanged"/> - see that parameter's own doc comment for why this doesn't just render
    /// the status inline itself.</summary>
    private void OnIndicatorStatusChanged(string? status) => SafeInvoke(() =>
    {
        _indicatorBackgroundStatus = status;
        return PublishStatusAsync();
    });

    private void OnIndicatorDataReady() => SafeInvoke(async () =>
    {
        await PushIndicatorsAndChecksAsync();

        // Background data can be the first series ever to land on an optional pane (ChartPane.TradingView) -
        // without a pass here that pane would sit at whatever sliver lightweight-charts gives a new pane.
        await ApplyProportionalPaneHeightsAsync();
        StateHasChanged();
    });

    protected override async Task OnInitializedAsync()
    {
        // _settings is a single long-lived instance (saved settings are copied INTO it, see CopySettings),
        // so handing over its method once stays correct for the component's whole lifetime.
        if (IndicatorProvider is IIndicatorVisibilityAware visibilityAware)
        {
            visibilityAware.SetVisibilityResolver(_settings.IsSeriesVisible);
        }

        // Optional: some providers need slower background work for certain indicators (e.g. a
        // period-anchored VWAP needing history the fast display-interval window doesn't cover) and report
        // progress/completion through this rather than blocking every indicator push on it - see
        // IIndicatorBackgroundStatus's own doc comment.
        if (IndicatorProvider is IIndicatorBackgroundStatus backgroundStatus)
        {
            backgroundStatus.StatusChanged += OnIndicatorStatusChanged;
            backgroundStatus.DataReady += OnIndicatorDataReady;
        }

        _watchlistItems = await WatchlistProvider.GetWatchlistAsync();
        foreach (var item in _watchlistItems)
        {
            _watchlistBySymbol[item.Symbol] = item;
        }

        var saved = SettingsStore != null ? await SettingsStore.LoadAsync() : null;

        SelectedSymbol = _pendingHostSymbol
            ?? (saved?.Symbol != null && _watchlistBySymbol.ContainsKey(saved.Symbol)
                ? saved.Symbol
                : InitialSymbol ?? _watchlistItems.FirstOrDefault()?.Symbol);
        _initialSymbolChosen = true;

        if (saved != null)
        {
            SelectedInterval = saved.Interval;
            CopySettings(saved.Settings, _settings);
        }

        if (SelectedSymbol != null)
        {
            // The saved symbol wins over InitialSymbol above, so a coupled host panel can't assume the chart
            // shows what it passed in - tell it what was actually chosen.
            await SymbolChanged.InvokeAsync(SelectedSymbol);

            try
            {
                await ReloadDataAsync();
            }
            catch (Exception ex)
            {
                // ReloadDataAsync pushes into the chart/indicator panes, which aren't guaranteed to be fully
                // ready this early (OnAfterRenderAsync/InitMainChartAsync runs after this, not before) - a
                // failure here must not stop OnInitializedAsync from completing. Reported live as exactly
                // that: an exception here previously aborted the component's entire first render, so even
                // _watchlistItems (already loaded above) never made it to the DOM - "chart shows, watchlist
                // doesn't" (misleadingly, since it's really "neither showed from a fresh render - the chart
                // area then still displayed the WebView's leftover DOM from the same host page's earlier
                // renders/reload"). The chart itself recovers once InitMainChartAsync runs normally on the
                // next OnAfterRenderAsync.
                System.Diagnostics.Debug.WriteLine($"[TradingChartPage] Initial ReloadDataAsync failed: {ex}");
            }
        }

        StartWatchlistRefreshPolling();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);

        if (_initMainChart) { _initMainChart = false; await InitMainChartAsync(); }

        // Independent of the chart itself (the handles/watchlist column exist in the markup regardless of
        // whether the chart has finished initializing yet), so this only needs to run once, on first render.
        if (firstRender)
        {
            await SetupWatchlistResizeAsync();
            await SetupInfoPanelResizeAsync();
        }
    }

    /// <summary>
    /// Wires up the drag handle between the chart and the watchlist column (see chartInterop.js's
    /// setupColumnResize) - the actual dragging is handled entirely in JS for immediate visual feedback, this
    /// only registers where the resulting final width should be reported back to (OnWatchlistResizedAsync).
    /// </summary>
    private async Task SetupWatchlistResizeAsync()
    {
        _interopModule ??= await JsRuntime.InvokeAsync<IJSObjectReference>("import", "./_content/CryptoManager.Net.Charts/chartInterop.js");
        _dotNetRef ??= DotNetObjectReference.Create(this);
        await _interopModule.InvokeVoidAsync("setupColumnResize", _watchlistResizeHandleId, _watchlistContainerId, _dotNetRef,
            nameof(OnWatchlistResizedAsync), MinWatchlistWidthPx, MaxWatchlistWidthPx);
    }

    [JSInvokable]
    public Task OnWatchlistResizedAsync(double widthPx)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        _settings.WatchlistWidthPx = Math.Clamp(widthPx, MinWatchlistWidthPx, MaxWatchlistWidthPx);
        _ = PersistSettingsAsync();
        SafeInvoke(StateHasChanged);
        return Task.CompletedTask;
    }

    /// <summary>Same drag-handle approach as <see cref="SetupWatchlistResizeAsync"/>, just the row/height
    /// axis (chartInterop.js's setupRowResize) for the symbol info panel below the watchlist list.</summary>
    private async Task SetupInfoPanelResizeAsync()
    {
        _interopModule ??= await JsRuntime.InvokeAsync<IJSObjectReference>("import", "./_content/CryptoManager.Net.Charts/chartInterop.js");
        _dotNetRef ??= DotNetObjectReference.Create(this);
        await _interopModule.InvokeVoidAsync("setupRowResize", _infoPanelResizeHandleId, _infoPanelContainerId, _dotNetRef,
            nameof(OnInfoPanelResizedAsync), MinInfoPanelHeightPx, MaxInfoPanelHeightPx);
    }

    [JSInvokable]
    public Task OnInfoPanelResizedAsync(double heightPx)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        _settings.WatchlistInfoPanelHeightPx = Math.Clamp(heightPx, MinInfoPanelHeightPx, MaxInfoPanelHeightPx);
        _ = PersistSettingsAsync();
        SafeInvoke(StateHasChanged);
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (IndicatorProvider is IIndicatorBackgroundStatus backgroundStatus)
        {
            backgroundStatus.StatusChanged -= OnIndicatorStatusChanged;
            backgroundStatus.DataReady -= OnIndicatorDataReady;
        }

        SubscribeOverlay(null);

        // Best-effort FINAL capture, before _disposed is set or anything else is torn down - the periodic
        // poll (every 4s) can easily miss a resize made shortly before the user closes the app, reported
        // live as "pane heights still not saved". This needs to be a real await (IAsyncDisposable, which
        // Blazor's renderer awaits properly during component teardown) rather than a blocking call inside a
        // plain synchronous Dispose() - blocking here would risk deadlocking on the same sync context the
        // JS interop call needs to resume on. Bounded to 2s so a chart/JS bridge that's already gone by the
        // time this runs (a plausible app-shutdown race) can't hang the app closing indefinitely.
        try
        {
            await Task.WhenAny(CapturePaneHeightsAndPersistNowAsync(), Task.Delay(TimeSpan.FromSeconds(2)));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TradingChartPage] Final pane-height capture on dispose failed: {ex}");
        }

        _disposed = true;

        // Disposing the timer makes PollPaneHeightsAsync's WaitForNextTickAsync return false, ending that
        // loop naturally - same PeriodicTimer-disposal pattern AppChartDataProvider's own live-ticker poll
        // already uses.
        _paneHeightPollTimer?.Dispose();
        _watchlistRefreshTimer?.Dispose();

        _liveTickerSubscription?.Dispose();

        if (_interopModule != null)
        {
            try
            {
                await _interopModule.InvokeVoidAsync("offResize");
                await _interopModule.InvokeVoidAsync("teardownColumnResize", _watchlistResizeHandleId);
                await _interopModule.InvokeVoidAsync("teardownRowResize", _infoPanelResizeHandleId);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TradingChartPage] offResize during dispose failed: {ex}");
            }

            try
            {
                await _interopModule.DisposeAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TradingChartPage] Interop module dispose failed: {ex}");
            }
        }

        _dotNetRef?.Dispose();
    }

    /// <summary>
    /// Marshals a live-ticker callback (fired from a background PeriodicTimer, e.g.
    /// AppChartDataProvider.PollAsync) onto the component's own sync context via InvokeAsync, but safely -
    /// reported live as a NullReferenceException in Microsoft.Maui.Dispatching.DispatcherExtensions.
    /// DispatchAsync while closing the app: a tick can still be in flight from that background timer at
    /// exactly the moment the MAUI window/page is being torn down, and by then the dispatcher's own
    /// underlying handler can already be gone. There's nothing actionable to do about a callback racing an
    /// app shutdown - it just needs to not crash. _disposed short-circuits the common case (already know
    /// we're shutting down) and the try/catch covers the remaining race window between that check and the
    /// dispatch actually landing.
    /// </summary>
    private void SafeInvoke(Action action) => SafeInvoke(() => { action(); return Task.CompletedTask; });

    private void SafeInvoke(Func<Task> asyncAction)
    {
        if (_disposed || ChartHostLifecycle.IsShuttingDown)
        {
            return;
        }

        _ = SafeInvokeCoreAsync(asyncAction);
    }

    private async Task SafeInvokeCoreAsync(Func<Task> work)
    {
        try
        {
            await InvokeAsync(work);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TradingChartPage] Dispatcher invoke failed (likely an app-shutdown race): {ex}");
        }
    }

    /// <summary>
    /// Used to subscribe a separate IChartDataProvider.SubscribeLiveTickerAsync per watchlist row (up to
    /// ~100 of them, one per symbol) - fine for a host whose implementation is a real WebSocket subscription
    /// (cheap, shared connection, CryptoManager.Net.UI), but reported live as MAUI's REST-poll-based
    /// implementation (AppChartDataProvider, no WebSocket/auth) spinning up ~100 INDEPENDENT PeriodicTimers
    /// each polling every 7s - on the order of 850+ HTTP requests/minute just to keep the watchlist's prices
    /// current. Replaced with a single periodic full-watchlist refresh instead: one WatchlistProvider.
    /// GetWatchlistAsync() call (the same single batched REST call already used for the very first load)
    /// every ~15s updates every row at once, regardless of how many symbols are in it. The actively charted
    /// symbol keeps its own dedicated, genuinely real-time subscription (EnsureLiveCandleSubscriptionAsync) -
    /// this only concerns the OTHER, not-currently-viewed rows, where a ~15s staleness window is an
    /// acceptable trade for cutting the request volume roughly a hundredfold.
    /// </summary>
    private void StartWatchlistRefreshPolling() => _ = PollWatchlistRefreshAsync();

    private async Task PollWatchlistRefreshAsync()
    {
        _watchlistRefreshTimer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await _watchlistRefreshTimer.WaitForNextTickAsync())
        {
            if (_disposed || ChartHostLifecycle.IsShuttingDown)
            {
                break;
            }

            try
            {
                var refreshed = await WatchlistProvider.GetWatchlistAsync();
                _watchlistBySymbol.Clear();
                foreach (var item in refreshed)
                {
                    _watchlistBySymbol[item.Symbol] = item;
                }

                _watchlistItems = refreshed;
                SafeInvoke(StateHasChanged);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TradingChartPage] PollWatchlistRefreshAsync failed: {ex}");
            }
        }
    }

    /// <summary>Toolbar search / watchlist click - a change from inside the chart, so the host hears about it
    /// via <see cref="SymbolChanged"/>.</summary>
    private Task OnSymbolChangedAsync(string? symbol) => ChangeSymbolAsync(symbol, notifyHost: true);

    /// <summary>
    /// Host panel → chart: shows <paramref name="symbol"/> exactly like a watchlist click would, but without
    /// raising <see cref="SymbolChanged"/> (the host already knows - raising it would just bounce back).
    /// The symbol doesn't have to be in the watchlist; DataProvider decides whether it can be charted.
    /// </summary>
    public Task SelectSymbolAsync(string symbol) => InvokeAsync(() =>
    {
        // Still inside OnInitializedAsync's awaits (watchlist/settings loading): it would overwrite
        // SelectedSymbol with the saved one right after - so this becomes the initial symbol instead.
        if (!_initialSymbolChosen)
        {
            _pendingHostSymbol = symbol;
            return Task.CompletedTask;
        }

        return ChangeSymbolAsync(symbol, notifyHost: false);
    });

    /// <summary>
    /// Host → chart: the data provider now answers differently for the shown symbol (the DCA-bot page shows a
    /// backtest's Binance candles for a Bybit pair, D2) - reloads like an interval switch; symbol, interval and
    /// <see cref="SymbolChanged"/> stay untouched.
    /// </summary>
    public Task ReloadAsync() => InvokeAsync(() => _initialSymbolChosen ? ReloadDataAsync() : Task.CompletedTask);

    private string? _pendingHostSymbol;
    private bool _initialSymbolChosen;

    private async Task ChangeSymbolAsync(string? symbol, bool notifyHost)
    {
        if (string.IsNullOrWhiteSpace(symbol) || symbol == SelectedSymbol)
        {
            return;
        }

        // Proactively clear rather than waiting for OrderPanel's own next render to notify - without this,
        // the PREVIOUS symbol's SL/TP briefly stayed visible on the new chart until that render happened.
        await ApplyOrderLevelAsync(isStopLoss: true, show: false, 0, 0);
        await ApplyOrderLevelAsync(isStopLoss: false, show: false, 0, 0);

        SelectedSymbol = symbol;

        // Started before the reload but not awaited first: the host panel follows while the candles load, and
        // a slow host handler (seen live: the overlay demo fetching its own candles) doesn't delay the chart.
        var hostNotified = notifyHost ? SymbolChanged.InvokeAsync(symbol) : Task.CompletedTask;

        await ReloadDataAsync();
        _ = PersistSettingsAsync();
        await hostNotified;
    }

    private async Task OnIntervalChangedAsync(TimeSpan interval)
    {
        if (interval == SelectedInterval)
        {
            return;
        }

        SelectedInterval = interval;
        await ReloadDataAsync();
        _ = PersistSettingsAsync();
    }

    /// <summary>Mirrors ChartToolbar's own "Trade" button toggle - used by OrderPanel's close (X) button, so
    /// closing it from either place keeps _settings.ShowOrderPanel (and its persistence) as the one source
    /// of truth instead of a separate local bool.</summary>
    private void ToggleOrderPanel()
    {
        _settings.ShowOrderPanel = !_settings.ShowOrderPanel;
        _ = PersistSettingsAsync();
        StateHasChanged();
    }

    private async Task OnSettingsChangedAsync()
    {
        await ApplyChartTypeVisibilityAsync();
        await PushCandleDataAsync();
        await ApplyIndicatorVisibilityAsync();

        // Re-runs every label's placement logic, which itself checks the live ShowIndicatorLabels value
        // (see SetLabelMarkerAsync) - the one settings change that isn't just a visibility/height flip on
        // already-current data, so it needs an actual recompute pass rather than an ApplyOptions toggle.
        // Also what removes a pane whose last series was just hidden, or re-creates one just shown again -
        // so it has to run BEFORE the height pass below, which sizes whatever panes exist afterwards.
        if (IndicatorProvider != null)
        {
            await PushIndicatorsAndChecksAsync();
        }

        await ApplyProportionalPaneHeightsAsync();

        StateHasChanged();
        _ = PersistSettingsAsync();
    }

    /// <summary>Fire-and-forget on purpose - persisting settings must never block a UI interaction (symbol
    /// switch, interval switch, toggling an indicator) on a file write completing.</summary>
    private Task PersistSettingsAsync() =>
        SettingsStore?.SaveAsync(new ChartSettingsSnapshot(SelectedSymbol, SelectedInterval, _settings)) ?? Task.CompletedTask;

    private static void CopySettings(ChartDisplaySettings from, ChartDisplaySettings to)
    {
        to.ChartType = from.ChartType;
        to.ShowIndicatorLabels = from.ShowIndicatorLabels;
        to.HiddenSeriesKeys = new HashSet<string>(from.HiddenSeriesKeys);
        to.PaneHeightFractions = new Dictionary<string, double>(from.PaneHeightFractions);
        to.WatchlistWidthPx = from.WatchlistWidthPx;
        to.WatchlistInfoPanelHeightPx = from.WatchlistInfoPanelHeightPx;
        to.ShowOrderPanel = from.ShowOrderPanel;
        to.WatchlistCollapsed = from.WatchlistCollapsed;
    }

    /// <summary>Only a host that opted in (<see cref="WatchlistCollapsible"/>) ever hides the watchlist - a
    /// collapsed state saved by such a host must not hide it for one that didn't (they can share a store).</summary>
    private bool WatchlistHidden => WatchlistCollapsible && _settings.WatchlistCollapsed;

    private readonly List<IndicatorMenuEntry> _availableIndicators = [];
    private readonly HashSet<string> _knownIndicatorKeys = [];

    /// <summary>
    /// Builds up ChartToolbar's "Indikatoren" menu contents as real series are actually seen (rather than a
    /// hardcoded fixed list), so it naturally reflects whatever the current IIndicatorDataProvider offers -
    /// grouped by a label derived from the key's own naming convention (see GroupLabelFor), letting e.g.
    /// "RSI 7" and "RSI 14" be toggled independently under an "RSI" heading instead of one shared switch.
    /// </summary>
    private void RegisterIndicatorEntry(IndicatorSeries s)
    {
        if (s.Toggle is { } toggle)
        {
            _seriesToggleKeys[s.Key] = toggle.Key;
            RegisterIndicatorEntry(toggle.Key, toggle.DisplayName, toggle.Group);
        }
        else
        {
            RegisterIndicatorEntry(s.Key, s.DisplayName);
        }
    }

    /// <summary>A series' visibility, following its <see cref="IndicatorSeries.Toggle"/> when it has one -
    /// the menu only ever writes the toggle's key into <see cref="ChartDisplaySettings.HiddenSeriesKeys"/>.</summary>
    private bool IsSeriesKeyVisible(string seriesKey) =>
        _settings.IsSeriesVisible(_seriesToggleKeys.GetValueOrDefault(seriesKey, seriesKey));

    private void RegisterIndicatorEntry(string key, string displayName, string? group = null)
    {
        if (_knownIndicatorKeys.Add(key))
        {
            _availableIndicators.Add(new IndicatorMenuEntry(key, displayName, group ?? GroupLabelFor(key)));
        }
    }

    private static string GroupLabelFor(string key) => key switch
    {
        _ when key.StartsWith("dema", StringComparison.Ordinal) => "DEMA",
        _ when key.StartsWith("vwap", StringComparison.Ordinal) => "VWAP",
        _ when key.StartsWith("macd", StringComparison.Ordinal) => "MACD",
        _ when key.StartsWith("rsi", StringComparison.Ordinal) => "RSI",
        _ when key.StartsWith("poc", StringComparison.Ordinal) => "Volumenprofil",
        _ => "Weitere"
    };

    private async Task ReloadDataAsync()
    {
        if (SelectedSymbol == null)
        {
            return;
        }

        // A host calling SelectSymbolAsync can start a switch while an earlier load is still fetching (e.g.
        // the initial one) - whichever load is no longer the latest drops its result instead of pushing the
        // previous symbol's candles over the newer one's.
        var generation = ++_reloadGeneration;
        var symbol = SelectedSymbol;
        var interval = SelectedInterval;

        // Set BEFORE the first await so the full-overlay spinner (TradingChartPage.razor) and the status bar
        // text both reflect it from the very start of the fetch, not just once something is already slow.
        _isLoadingSymbol = true;
        _symbolLoadStatus = $"Lade {SelectedSymbol}...";
        _ = PublishStatusAsync();

        try
        {
            _noMoreHistoryAvailable = false;

            var start = DateTime.UtcNow - TimeSpan.FromTicks(interval.Ticks * (DefaultCandleCount + 100));
            var candles = await DataProvider.GetCandlesAsync(symbol, interval, start);
            if (generation != _reloadGeneration)
            {
                return;
            }

            _candles = candles;
            _candlesFor = (symbol, interval);

            _heikinAshiAvailable = IndicatorProvider != null
                && await IndicatorProvider.GetHeikinAshiAsync(SelectedSymbol, SelectedInterval, _candles) != null;
            if (generation != _reloadGeneration)
            {
                return;
            }

            await PushAllDataAsync();

            // Re-fit the visible range to the freshly loaded data on every symbol/interval switch, not just
            // the very first load - without this, switching symbols kept whatever bar range/zoom the
            // PREVIOUS symbol's view was left at, which for a very different price range or a much finer
            // interval (e.g. switching to 1m/5m) could leave the view pointing at a slice of the new data
            // that doesn't include the most recent bar at all. That in turn was reported live as both "scale
            // doesn't adjust to the new coin" and "no labels/VWAP show up on the 5-minute chart" - the
            // last-point labels/markers are anchored at the true last bar, which was simply outside the
            // (stale) visible range.
            await ShowRecentRangeAsync();

            // Separate from the time-axis fit above: dragging on a PRICE axis sets that price scale's own
            // autoScale to false and locks it to whatever range was dragged to, permanently, until explicitly
            // re-enabled - reported live as "works fine until I manually zoom once, then every later coin
            // switch shows no candles / MACD looks cut off", because the Y-axis stayed stuck at the previous
            // symbol's price range instead of fitting the new one. Restoring autoScale here undoes any
            // earlier manual zoom, matching how it already behaves on first ever load.
            await ResetPriceScalesAsync();

            await EnsureLiveCandleSubscriptionAsync();
        }
        finally
        {
            // Runs on every exit path (success or an exception, e.g. a failed fetch) so the overlay/status
            // text can never get stuck showing "Lade ..." forever - unless a newer load has taken over, which
            // resets them itself once it's done.
            if (generation == _reloadGeneration)
            {
                _isLoadingSymbol = false;
                _symbolLoadStatus = null;
                _ = PublishStatusAsync();
            }

            SafeInvoke(StateHasChanged);
        }
    }

    private int _reloadGeneration;

    /// <summary>Symbol and interval the loaded <see cref="_candles"/> belong to. Selected* change the moment the user
    /// picks another one, the candles only when the reload has fetched them - in between they don't match.</summary>
    private (string? Symbol, TimeSpan Interval) _candlesFor;

    /// <summary>See the comment at the ReloadDataAsync call site for why this exists.</summary>
    private async Task ResetPriceScalesAsync()
    {
        if (_mainChart == null)
        {
            return;
        }

        var mainScale = await _mainChart.PriceScale("right", 0);
        await mainScale.SetAutoScale(true);

        if (IndicatorProvider != null)
        {
            foreach (var pane in _paneOrder.Skip(1).ToArray())
            {
                var scale = await _mainChart.PriceScale("right", _paneOrder.IndexOf(pane));
                await scale.SetAutoScale(true);

                if (pane == ChartPane.Rsi)
                {
                    // RSI already carries its own centered value label under the diagram (see
                    // PushOneIndicatorSeriesAsync's SetLabelMarkerAsync call) plus the 60/50/37 dotted
                    // reference lines drawn directly on the chart body - the auto-generated axis tick marks
                    // were reported as visual clutter on top of that. Tried hiding the whole scale
                    // (PriceScaleOptions.Visible = false) first, but that broke ChartComponent.Resize() for
                    // the WHOLE chart on every later container resize (reported live right after) - a real
                    // LightweightCharts.Blazor/lightweight-charts layout bug, matching several other
                    // confirmed bugs in this exact library version. Visible stays true (keeps that pane's
                    // scale column reserved so resize's internal width math stays consistent); only the tick
                    // marks and the border line are turned off here, and the reference lines' own axis badges
                    // below.
                    await scale.ApplyOptions(new PriceScaleOptions { TicksVisible = false, BorderVisible = false });
                }
            }
        }
    }

    /// <summary>
    /// Manual "something looks wrong, force a clean reload" escape hatch: discards every candle from the
    /// first currently VISIBLE one onward (not the whole loaded set - panned-in older history to the left
    /// stays untouched) and re-fetches that range from the server. DataProvider.RefreshAsync is what
    /// actually discards anything cached locally first (CoinMonsterMaui's AppChartDataProvider deletes those
    /// rows from CandleCache) - without that, GetCandlesAsync would just hand back the same possibly-stale
    /// cached data again. The Web host has nothing cached locally, so RefreshAsync is a no-op there and this
    /// is just a plain re-fetch.
    /// </summary>
    private async Task OnRefreshClickedAsync()
    {
        if (SelectedSymbol == null || _mainTimeScale == null || _candles.Count == 0 || _isRefreshing)
        {
            return;
        }

        _isRefreshing = true;
        try
        {
            var logicalRange = await _mainTimeScale.GetVisibleLogicalRange();
            var fromIndex = logicalRange != null ? Math.Clamp((int)Math.Floor(logicalRange.From), 0, _candles.Count - 1) : 0;
            var fromTime = _candles[fromIndex].OpenTime;
            var visibleTimeRange = await _mainTimeScale.GetVisibleRange();

            await DataProvider.RefreshAsync(SelectedSymbol, SelectedInterval, fromTime);

            var kept = _candles.Where(x => x.OpenTime < fromTime).ToList();
            kept.AddRange(await DataProvider.GetCandlesAsync(SelectedSymbol, SelectedInterval, fromTime));
            _candles = kept;

            await PushAllDataAsync();

            if (visibleTimeRange != null)
            {
                await _mainTimeScale.SetVisibleRange(visibleTimeRange);
            }

            SafeInvoke(StateHasChanged);
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    /// <summary>
    /// Sets the visible range to the most recent <see cref="DefaultCandleCount"/> bars rather than
    /// FitContent() (fit EVERY currently loaded bar into view). _candles can grow well past that default
    /// window over a long session (CheckLoadMoreHistoryAsync prepends older history every time the user
    /// pans back near the left edge), and FitContent squeezing all of that accumulated history into one
    /// viewport was reported live as candles rendering needle-thin compared to TradingView's own default
    /// view of the same symbol. A normal recent window is what "show the candles optimally" on a fresh
    /// symbol/interval load actually means - not the maximum possible history crammed into the viewport.
    /// </summary>
    private async Task ShowRecentRangeAsync()
    {
        if (_mainTimeScale == null || _candles.Count == 0)
        {
            return;
        }

        var to = _candles.Count - 1;
        var from = Math.Max(0, to - DefaultCandleCount);
        await _mainTimeScale.SetVisibleLogicalRange(new LogicalRange { From = from, To = to });
    }

    private async Task PushAllDataAsync()
    {
        await PushCandleDataAsync();

        if (IndicatorProvider != null)
        {
            await PushIndicatorsAndChecksAsync();
            await ApplyProportionalPaneHeightsAsync();
        }

        // Every path that replaces _candles ends up here (symbol/interval switch, history/newer loads,
        // refresh, candle-close reconcile) - the overlay's segments/markers snap onto those bars.
        await ApplyOverlayAsync();
    }

    private async Task InitMainChartAsync()
    {
        if (_mainChart == null)
        {
            return;
        }

        await _mainChart.InitializationCompleted;
        var options = BuildDarkChartOptions();
        // AutoSize (lightweight-charts' own internal ResizeObserver on the container) is deliberately left
        // off, not on. With it on, its internal observer and our own explicit ResizeMainChartAsync fallback
        // (see SetupResizeFallbackAsync) both react to the same container and can race - reported live as
        // the chart staying clipped to a too-small rectangle (blank space to the right and below it) that
        // persisted even after switching our own fallback from a window-resize listener to a ResizeObserver.
        // A raced AutoSize callback firing after ours with a stale/smaller measurement would reproduce
        // exactly that. Disabling it makes our own explicit measure-then-resize path the single source of
        // truth for the chart's size.
        options.AutoSize = false;
        options.Layout!.Panes = new LayoutPanesOptions { EnableResize = true, SeparatorColor = Color.FromArgb(0x33, 0x38, 0x3d) };
        await _mainChart.ApplyOptions(options);

        _candleSeries = await _mainChart.AddCandlestickSeries();
        _lineSeries = await _mainChart.AddLineSeries(new LineStyleOptions { Color = Color.DodgerBlue, LineWidth = 2, Visible = false });

        // Volume lives in the SAME pane as the candles (paneIndex 0) but bound to its own price scale
        // ("volume", not the default price axis the candles use), so it gets its own independent value
        // range instead of fighting the candlesticks for the same axis. ScaleMargins{Top=0.8,Bottom=0}
        // squeezes that scale's 0-1 range into just the bottom 20% of the pane's height - the standard
        // TradingView-style "volume bars at the foot of the price chart" layout.
        _volumeSeries = await _mainChart.AddHistogramSeries(new HistogramStyleOptions
        {
            PriceScaleId = "volume",
            PriceFormat = new PriceFormatOptions { Type = PriceFormatType.Volumne },
            PriceLineVisible = false,
            LastValueVisible = false
        }, 0);
        var volumeScale = await _mainChart.PriceScale("volume", 0);
        await volumeScale.ApplyOptions(new PriceScaleOptions { ScaleMargins = new PriceScaleMargins { Top = 0.8, Bottom = 0 } });

        _mainTimeScale = await _mainChart.TimeScale();

        // These are plain C# events (not Task-returning), so an async lambda subscribed to them is
        // effectively "async void" - nothing awaits it, so nothing can catch an exception it throws. Under
        // normal Task-returning async code an unhandled exception just faults that one Task, but an
        // unhandled exception from an async-void-shaped handler propagates directly to the host and was
        // reported live as crashing the whole Blazor render pipeline ("An unhandled error has occurred",
        // with resize/interop broken for the rest of the session afterward) - reproducible right at initial
        // load, when SizeChanged/VisibleLogicalRangeChanged fire heavily while panes are still being created
        // one at a time (PushIndicatorDataAsync/PushCheckDataAsync add series - and therefore panes -
        // individually with awaits between them, so a SizeChanged firing mid-sequence could plausibly see a
        // pane count ApplyProportionalPaneHeightsAsync doesn't expect yet). Every handler here must catch
        // its own exceptions - nothing else will - and the _disposed check guards the other half of the
        // original symptom: a handler firing after Dispose() has already torn down the chart's JS side.
        _mainTimeScale.VisibleLogicalRangeChanged += async (s, e) =>
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                await CheckLoadMoreHistoryAsync(e);
                await CheckLoadNewerDataAsync(e);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TradingChartPage] VisibleLogicalRangeChanged handler failed: {ex}");
            }
        };
        // ITimeScaleApi.SizeChanged used to trigger ApplyProportionalPaneHeightsAsync here, but its
        // SizeChangedArgs has the exact same int-vs-actually-fractional-number bug as
        // IPaneApi.GetHeight()/IChartApiBase.PaneSize() (see TryReadPaneHeightFractionsAsync's own comment)
        // - confirmed live as "The JSON value could not be converted to
        // LightweightCharts.Blazor.Models.Events.SizeChangedArgs" logged as an uncaught rejected promise on
        // EVERY firing. Unlike a plain method call, there's no way to intercept/re-implement an event
        // subscription's own argument deserialization from this side, so the handler body never even runs
        // when this throws - pane heights silently never got readjusted on resize through this path.
        // OnWindowResizeAsync (below) already reliably fires on the same container-size changes via our own
        // ResizeObserver-based chartInterop.js, with no complex argument type to deserialize (just a bare
        // JS-to-.NET method invocation) - it now also re-applies pane heights, making this broken
        // subscription redundant rather than something to keep working around.

        await PushAllDataAsync();

        await ShowRecentRangeAsync();
        await ResetPriceScalesAsync();
        await EnsureLiveCandleSubscriptionAsync();

        await SetupResizeFallbackAsync();
        StartPaneHeightPolling();
    }

    /// <summary>
    /// lightweight-charts' own AutoSize (a ResizeObserver on its container) has not proven reliable inside
    /// CryptoSeeker's MAUI WebView in the past (same class of timing issue already hit with ApexCharts'
    /// OnMounted/OnUpdated) - reported live as the chart still not filling the full width after a
    /// fullscreen toggle. This adds an explicit fallback: measure the container via chartInterop.js and
    /// call ChartComponent.Resize() once now and again on every browser/window resize event.
    /// </summary>
    private async Task SetupResizeFallbackAsync()
    {
        _interopModule ??= await JsRuntime.InvokeAsync<IJSObjectReference>("import", "./_content/CryptoManager.Net.Charts/chartInterop.js");
        _dotNetRef ??= DotNetObjectReference.Create(this);
        await _interopModule.InvokeVoidAsync("onResize", _chartContainerId, _dotNetRef, nameof(OnWindowResizeAsync));

        await ResizeMainChartAsync();
    }

    [JSInvokable]
    public async Task OnWindowResizeAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await ResizeMainChartAsync();
            await ApplyProportionalPaneHeightsAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TradingChartPage] OnWindowResizeAsync failed: {ex}");
        }
    }

    private async Task ResizeMainChartAsync()
    {
        if (_mainChart == null || _interopModule == null)
        {
            return;
        }

        var rect = await _interopModule.InvokeAsync<ElementRect>("getElementRect", _chartContainerId);
        if (rect.Width > 0 && rect.Height > 0)
        {
            await _mainChart.Resize(rect.Width, rect.Height, true);
        }
    }

    /// <summary>Size and viewport position of an element (chartInterop.js getElementRect).</summary>
    private record ElementRect(double Width, double Height, double Left = 0, double Top = 0);

    /// <summary>
    /// Candlestick and Line are two always-present series whose Visible flag is toggled opposite each
    /// other - lightweight-charts series can't morph type in place, so "Line mode" just means "hide the
    /// candlestick series, show the close-price line series" rather than swapping series instances.
    /// </summary>
    private async Task ApplyChartTypeVisibilityAsync()
    {
        if (_candleSeries == null || _lineSeries == null)
        {
            return;
        }

        var lineVisible = _settings.ChartType == ChartDisplayType.Line;
        await _candleSeries.ApplyOptions(new CandlestickStyleOptions { Visible = !lineVisible });
        await _lineSeries.ApplyOptions(new LineStyleOptions { Visible = lineVisible });
    }

    /// <summary>
    /// Heikin-Ashi mode feeds the SAME candlestick series Heikin-Ashi OHLC (from
    /// <see cref="IIndicatorDataProvider.GetHeikinAshiAsync"/>) instead of raw candles - it's still just
    /// Time/Open/High/Low/Close per bar, lightweight-charts doesn't need to know the difference.
    /// </summary>
    private async Task PushCandleDataAsync()
    {
        if (_candleSeries == null || _lineSeries == null)
        {
            return;
        }

        var source = _candles;
        if (_settings.ChartType == ChartDisplayType.HeikinAshi && IndicatorProvider != null && SelectedSymbol != null)
        {
            var heikinAshi = await IndicatorProvider.GetHeikinAshiAsync(SelectedSymbol, SelectedInterval, _candles);
            if (heikinAshi != null)
            {
                source = heikinAshi;
            }
        }

        await _candleSeries.SetData(source.Select(x => new CandlestickData<long>
        {
            Time = x.OpenTime.ToUnix(),
            Open = (double)x.Open,
            High = (double)x.High,
            Low = (double)x.Low,
            Close = (double)x.Close
        }));

        await _lineSeries.SetData(_candles.Select(x => new LineData<long> { Time = x.OpenTime.ToUnix(), Value = (double)x.Close }));

        // Volume always reflects the REAL candles, not Heikin-Ashi's synthetic OHLC (HA only transforms the
        // price columns - traded volume is unaffected either way).
        if (_volumeSeries != null)
        {
            await _volumeSeries.SetData(_candles.Select(x => new HistogramData<long>
            {
                Time = x.OpenTime.ToUnix(),
                Value = (double)x.Volume,
                Color = x.Close >= x.Open ? Color.FromArgb(0x80, 0x3d, 0xd6, 0x8c) : Color.FromArgb(0x80, 0xf6, 0x46, 0x5d)
            }));
        }

        await ApplyChartTypeVisibilityAsync();
    }

    /// <summary>
    /// Indicators and checks together, then every pane left without a visible series is removed - one
    /// place for all callers, so a toggle, a reload and a background DataReady all end in the same layout.
    /// Push order doesn't matter for placement: <see cref="AddSeriesOnPaneAsync{TSeries}"/> puts each new
    /// pane at its <see cref="PaneDisplayOrder"/> position regardless of when it gets created.
    /// </summary>
    private async Task PushIndicatorsAndChecksAsync()
    {
        if (_mainChart == null || IndicatorProvider == null || SelectedSymbol == null)
        {
            return;
        }

        await _indicatorPushLock.WaitAsync();
        try
        {
            // Read inside the lock: a push that had to wait uses the state of when it runs, not of when it was asked.
            // While a reload still fetches, the candles are the previous interval's: indicators computed from them
            // would carry that interval's time points onto the new chart (seen live: 5m DEMA/MACD/RSI points on the
            // 1h chart after quick switches). The reload pushes again once its candles are in.
            if (SelectedSymbol == null || _candlesFor != (SelectedSymbol, SelectedInterval))
            {
                return;
            }

            var series = await IndicatorProvider.GetIndicatorsAsync(SelectedSymbol, SelectedInterval, _candles);
            await PushIndicatorDataAsync(series);
            await PushCheckDataAsync();
            await ClearStaleIndicatorSeriesAsync(series.Select(s => s.Key).ToHashSet());
            await ApplyIndicatorVisibilityAsync();
            await RemoveHiddenPanesAsync();
        }
        finally
        {
            _indicatorPushLock.Release();
        }
    }

    /// <summary>
    /// One indicator push at a time. A reload and a background DataReady used to interleave at their awaits: both
    /// found a series key not created yet and each added a series - the first stayed in the chart as an orphan,
    /// never updated or cleared again, and its old time points kept shaping the shared time axis (seen live: the
    /// TradingView pane's 15m points left on the 1h chart, so the newest 1h candles stood four times as far apart).
    /// </summary>
    private readonly SemaphoreSlim _indicatorPushLock = new(1, 1);

    /// <summary>
    /// Adds a series via <paramref name="add"/> (given the pane index to use) on the logical
    /// <paramref name="pane"/>, creating that pane first if it doesn't exist yet. lightweight-charts can only
    /// append a new pane at the end, so a new one is appended and then moved up to its
    /// <see cref="PaneDisplayOrder"/> position. Returns null - and creates nothing - when the pane doesn't
    /// exist and none of its series is visible: a pane is only ever there to show something.
    /// </summary>
    private async Task<TSeries?> AddSeriesOnPaneAsync<TSeries>(ChartPane pane, Func<int, Task<TSeries>> add) where TSeries : class
    {
        var index = _paneOrder.IndexOf(pane);
        if (index >= 0)
        {
            return await add(index);
        }

        if (!PaneHasVisibleSeries(pane))
        {
            return null;
        }

        var appendedAt = _paneOrder.Count;
        _paneLayoutPending = true;
        var series = await add(appendedAt);

        var position = Array.IndexOf(PaneDisplayOrder, pane);
        var target = _paneOrder.Count(p => Array.IndexOf(PaneDisplayOrder, p) < position);
        _paneOrder.Insert(target, pane);

        if (target != appendedAt)
        {
            var panes = await _mainChart!.Panes();
            await panes[appendedAt].MoveTo(target);
        }

        return series;
    }

    /// <summary>
    /// Removes every pane (except the candles) none of whose series is visible any more. Collapsing it
    /// via SetHeight(0) is not enough: lightweight-charts clamps every pane to a minimum height, so an
    /// "empty" pane stayed as a strip with its own price scale - e.g. all Checks switched off still left
    /// the Checks pane showing. Removing a pane removes its series with it, so they're dropped from the
    /// lookups here too; the next push after one of them is shown again re-creates pane and series.
    /// </summary>
    private async Task RemoveHiddenPanesAsync()
    {
        if (_mainChart == null)
        {
            return;
        }

        foreach (var pane in _paneOrder.Skip(1).Where(p => !PaneHasVisibleSeries(p)).ToArray())
        {
            try
            {
                var index = _paneOrder.IndexOf(pane);
                _paneLayoutPending = true;
                await _mainChart.RemovePane(index);
                _paneOrder.RemoveAt(index);

                foreach (var key in _seriesPanes.Where(kv => kv.Value == pane).Select(kv => kv.Key).ToArray())
                {
                    _lineIndicatorSeries.Remove(key);
                    _baselineIndicatorSeries.Remove(key);
                    _histogramIndicatorSeries.Remove(key);
                    _checkSeries.Remove(key);
                    _labelMarkerPlugins.Remove(key);
                    _indicatorMarkerPlugins.Remove(key);
                }

                if (pane == ChartPane.Rsi)
                {
                    _rsiReferenceLinesAdded = false;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TradingChartPage] Removing hidden pane {pane} failed: {ex}");
            }
        }
    }

    /// <summary>
    /// Dynamically creates one lightweight-charts series per <see cref="IndicatorSeries"/> the provider
    /// returns (rather than hardcoding DEMA/MACD/RSI), keyed by <see cref="IndicatorSeries.Key"/> so repeat
    /// calls (reload/pan) update existing series instead of re-creating them.
    /// </summary>
    private async Task PushIndicatorDataAsync(IReadOnlyList<IndicatorSeries> series)
    {
        if (_mainChart == null)
        {
            return;
        }

        foreach (var s in series)
        {
            // Each series is independent - reported live as one indicator (VWAP Month) sometimes not
            // reappearing after a symbol/interval switch, root-caused to a transient interop failure on
            // an EARLIER series in this loop (there's no shortage of round-trips per series: AddLineSeries,
            // SetData, CreateSeriesMarkers, SetMarkers) throwing and aborting the whole unguarded loop,
            // silently skipping every series that would have come after it. A failure here must not cost
            // the rest of the list.
            try
            {
                await PushOneIndicatorSeriesAsync(s);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TradingChartPage] PushIndicatorDataAsync failed for '{s.Key}': {ex}");
            }
        }
    }

    private async Task PushOneIndicatorSeriesAsync(IndicatorSeries s)
    {
        if (_mainChart == null)
        {
            return;
        }

        _seriesPanes[s.Key] = s.Pane;
        RegisterIndicatorEntry(s);

        if (s.IsHistogram)
        {
            if (!_histogramIndicatorSeries.TryGetValue(s.Key, out var histSeries))
            {
                histSeries = await AddSeriesOnPaneAsync(s.Pane, index =>
                    _mainChart.AddHistogramSeries(new HistogramStyleOptions { PriceLineVisible = false, LastValueVisible = false }, index));
                if (histSeries == null)
                {
                    return;
                }

                _histogramIndicatorSeries[s.Key] = histSeries;
            }

            await histSeries.SetData(s.Points
                .Where(p => p.Value != null)
                .Select(p => new HistogramData<long> { Time = p.Time.ToUnix(), Value = p.Value!.Value, Color = p.Value >= 0 ? Color.Green : Color.Red }));
            return;
        }

        var series = await GetOrCreateSeriesAsync(s);
        if (series == null)
        {
            return;
        }

        // Point colours are matched by the ORIGINAL index into s.Points (PointColorsHex runs parallel to it),
        // so the index has to be captured before the null-value filter shifts everything.
        var points = s.Points
            .Select((p, index) => (p.Time, p.Value, Color: PointColor(s, index)))
            .Where(p => p.Value != null)
            .ToArray();

        if (series is ISeriesApi<long, BaselineStyleOptions> baselineSeries)
        {
            await baselineSeries.SetData(points.Select(p => ToBaselineData(s, p.Time, p.Value!.Value, p.Color)));
        }
        else if (series is ISeriesApi<long, LineStyleOptions> lineSeries)
        {
            await lineSeries.SetData(points.Select(p => new LineData<long> { Time = p.Time.ToUnix(), Value = p.Value!.Value, Color = p.Color }));
        }

        await SetIndicatorMarkersAsync(s.Key, series, s.Markers);

        if (!s.ShowLabel || points.Length == 0 || points[^1].Value is not { } lastValue)
        {
            // Nothing left to anchor a label to (e.g. an expensive indicator returned empty while it is
            // still loading or switched off) - clear rather than leave the previous symbol's label floating.
            if (_labelMarkerPlugins.TryGetValue(s.Key, out var stalePlugin))
            {
                await stalePlugin.SetMarkers(Array.Empty<SeriesMarkerPrice<long>>());
            }

            return;
        }

        if (s.Pane == ChartPane.Macd)
        {
            // MACD's own pane is small and already carries two lines plus a histogram - explicitly
            // asked to drop the line labels there entirely rather than crowd it further.
        }
        else if (s.Pane == ChartPane.Rsi)
        {
            // Centered under the diagram rather than at its own (constantly moving) last value,
            // so it doesn't ride up and down with the RSI line, or collide with DEMA/VWAP's
            // right-edge labels sharing the same horizontal band on the Overlay pane above.
            // rsi14/rsi7 are pinned at two slightly different low prices so both stay readable
            // instead of overlapping at the exact same spot.
            var centerTime = await GetVisibleCenterTimeAsync();
            var bottomPrice = s.Key == "rsi14" ? 15.0 : 8.0;
            await SetLabelMarkerAsync(s.Key, series, s.DisplayName, ParseColor(s.ColorHex), centerTime.ToUnix(), bottomPrice);
        }
        else
        {
            var labelTime = points[^1].Time.Add(SelectedInterval * LabelOffsetBars);
            await SetLabelMarkerAsync(s.Key, series, s.DisplayName, ParseColor(s.ColorHex), labelTime.ToUnix(), lastValue);
        }
    }

    /// <summary>
    /// The long-lived lightweight-charts series behind <paramref name="s"/>, created on first sight (same
    /// object persists across symbol/interval switches, until its pane is removed). Null while its pane
    /// doesn't exist because nothing on it is visible - see <see cref="AddSeriesOnPaneAsync{TSeries}"/>.
    /// </summary>
    private async Task<ISeriesApi<long>?> GetOrCreateSeriesAsync(IndicatorSeries s)
    {
        if (s.Style == IndicatorSeriesStyle.Baseline && _baselineIndicatorSeries.TryGetValue(s.Key, out var existingBaseline))
        {
            return existingBaseline;
        }

        if (s.Style == IndicatorSeriesStyle.Line && _lineIndicatorSeries.TryGetValue(s.Key, out var existingLine))
        {
            return existingLine;
        }

        var color = ParseColor(s.ColorHex);
        ISeriesApi<long> created;

        if (s.Style == IndicatorSeriesStyle.Baseline)
        {
            var baseline = await AddSeriesOnPaneAsync(s.Pane, index => _mainChart!.AddBaselineSeries(new BaselineStyleOptions
            {
                BaseValue = new BaseValuePrice { Price = s.BaseValue },
                TopLineColor = color,
                TopFillColor1 = ScaleAlpha(color, s.FillOpacityNearLine),
                TopFillColor2 = ScaleAlpha(color, s.FillOpacityNearBase),
                BottomLineColor = color,
                BottomFillColor1 = ScaleAlpha(color, s.FillOpacityNearBase),
                BottomFillColor2 = ScaleAlpha(color, s.FillOpacityNearLine),
                LineWidth = s.LineWidth,
                // Dashed and muted, matching TradingView's own dark-theme zero line - the library default
                // (solid light grey) reads as a hard white rule across the dark background.
                BaseLineVisible = true,
                BaseLineColor = Color.FromArgb(0x80, 0x5d, 0x63, 0x6a),
                BaseLineStyle = LineStyle.Dashed,
                PriceLineVisible = false,
                LastValueVisible = false
            }, index));
            if (baseline == null)
            {
                return null;
            }

            _baselineIndicatorSeries[s.Key] = baseline;
            created = baseline;
        }
        else
        {
            // Nothing shown on the price scale at all (PriceLineVisible - the full-width dashed line
            // that was reported live as "DEMA shows two flat horizontal lines" - and LastValueVisible,
            // the axis badge, both off). The label for this series instead floats in the plot area
            // right at its last point via SetLabelMarkerAsync - a series-markers plugin, not an axis
            // feature - matching what was asked for.
            var line = await AddSeriesOnPaneAsync(s.Pane, index => _mainChart!.AddLineSeries(
                new LineStyleOptions
                {
                    Color = color,
                    LineWidth = s.LineWidth,
                    LineVisible = s.LineVisible,
                    LastValueVisible = false,
                    PriceLineVisible = false,
                    CrosshairMarkerVisible = s.LineVisible
                },
                index));
            if (line == null)
            {
                return null;
            }

            _lineIndicatorSeries[s.Key] = line;
            created = line;

            if (s.Pane == ChartPane.Rsi && !_rsiReferenceLinesAdded)
            {
                // Static reference bands (60/50/37), not data - added once on whichever RSI-pane
                // series happens to be created first, and they stay attached to that series for its
                // whole lifetime (the same long-lived series object persists across symbol/interval
                // switches, so this never needs to run again).
                _rsiReferenceLinesAdded = true;
                foreach (var level in new[] { 60, 50, 37 })
                {
                    await line.CreatePriceLine(new PriceLineOptions
                    {
                        Price = level,
                        Color = Color.White,
                        LineWidth = 1,
                        LineStyle = LineStyle.Dotted,
                        AxisLabelVisible = false,
                        Title = level.ToString()
                    });
                }
            }
        }

        // Same once-per-series-lifetime reasoning as the RSI bands above; no axis label or title so the
        // pane's price scale keeps only its own round-number ticks.
        foreach (var level in s.ReferenceLines)
        {
            await created.CreatePriceLine(new PriceLineOptions
            {
                Price = level,
                Color = Color.FromArgb(0x8c, 0x78, 0x7e, 0x86),
                LineWidth = 1,
                LineStyle = LineStyle.Dashed,
                LineVisible = true,
                AxisLabelVisible = false,
                Title = string.Empty
            });
        }

        return created;
    }

    private static Color? PointColor(IndicatorSeries s, int index) =>
        s.PointColorsHex is { } colors && index < colors.Count && colors[index] is { } hex ? ParseColor(hex) : null;

    /// <summary>A per-bar colour applies to both sides - lightweight-charts already picks top vs. bottom by
    /// comparing the value to BaseValue, so only the side this point actually falls on ever shows.</summary>
    private static BaselineData<long> ToBaselineData(IndicatorSeries s, DateTime time, double value, Color? color) => new()
    {
        Time = time.ToUnix(),
        Value = value,
        TopLineColor = color,
        TopFillColor1 = color is { } c1 ? ScaleAlpha(c1, s.FillOpacityNearLine) : null,
        TopFillColor2 = color is { } c2 ? ScaleAlpha(c2, s.FillOpacityNearBase) : null,
        BottomLineColor = color,
        BottomFillColor1 = color is { } c3 ? ScaleAlpha(c3, s.FillOpacityNearBase) : null,
        BottomFillColor2 = color is { } c4 ? ScaleAlpha(c4, s.FillOpacityNearLine) : null
    };

    /// <summary>Scales a colour's own alpha by <paramref name="fraction"/>, keeping its hue - fill shades
    /// derived from the line's own colour instead of an unrelated fill colour.</summary>
    private static Color ScaleAlpha(Color color, double fraction) =>
        Color.FromArgb((int)Math.Clamp(color.A * fraction, 0, 255), color.R, color.G, color.B);

    private async Task SetIndicatorMarkersAsync(string key, ISeriesApi<long> series, IReadOnlyList<IndicatorMarker> markers)
    {
        if (!_indicatorMarkerPlugins.TryGetValue(key, out var plugin))
        {
            if (markers.Count == 0)
            {
                return;
            }

            plugin = await series.CreateSeriesMarkers(Array.Empty<SeriesMarkerPrice<long>>(), new SeriesMarkersOptions());
            _indicatorMarkerPlugins[key] = plugin;
        }

        // The plugin needs ascending time order across the whole set - a provider typically builds its
        // markers column by column, which runs backwards in time at every column boundary, and an unsorted
        // set was seen (CryptoSeeker's ChartV4) to make the plugin silently drop all of them.
        await plugin.SetMarkers(markers
            .OrderBy(m => m.Time)
            .Select((m, index) => new SeriesMarkerPrice<long>
            {
                Time = m.Time.ToUnix(),
                Price = m.Value,
                Position = SeriesMarkerPricePosition.AtPriceMiddle,
                Shape = m.Shape switch
                {
                    IndicatorMarkerShape.Square => SeriesMarkerShape.Square,
                    IndicatorMarkerShape.ArrowUp => SeriesMarkerShape.ArrowUp,
                    IndicatorMarkerShape.ArrowDown => SeriesMarkerShape.ArrowDown,
                    _ => SeriesMarkerShape.Circle
                },
                Size = m.Size,
                Color = ParseColor(m.ColorHex),
                Id = $"{key}-{index}",
                // Text defaults to null, and the JS renderer assumes a string - left unset it crashes the
                // whole chart ("Cannot read properties of null (reading 'length')") on first layout.
                Text = string.Empty
            })
            .ToArray());
    }

    /// <summary>
    /// Empties every indicator series the provider did NOT return this time. The built-in providers always
    /// return their full set, so this never fires for them - it matters for a provider that only returns
    /// some series while data is still loading: without it the PREVIOUS symbol's values would stay drawn
    /// (same interval, so even the timestamps line up) next to the new symbol's candles.
    /// </summary>
    private async Task ClearStaleIndicatorSeriesAsync(IReadOnlySet<string> currentKeys)
    {
        try
        {
            foreach (var (key, series) in _lineIndicatorSeries.Where(kv => !currentKeys.Contains(kv.Key)))
            {
                await series.SetData(Array.Empty<LineData<long>>());
                await ClearIndicatorMarkersAsync(key);
            }

            foreach (var (key, series) in _baselineIndicatorSeries.Where(kv => !currentKeys.Contains(kv.Key)))
            {
                await series.SetData(Array.Empty<BaselineData<long>>());
                await ClearIndicatorMarkersAsync(key);
            }

            foreach (var (_, series) in _histogramIndicatorSeries.Where(kv => !currentKeys.Contains(kv.Key)))
            {
                await series.SetData(Array.Empty<HistogramData<long>>());
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TradingChartPage] ClearStaleIndicatorSeriesAsync failed: {ex}");
        }
    }

    private async Task ClearIndicatorMarkersAsync(string key)
    {
        if (_indicatorMarkerPlugins.TryGetValue(key, out var markers))
        {
            await markers.SetMarkers(Array.Empty<SeriesMarkerPrice<long>>());
        }

        if (_labelMarkerPlugins.TryGetValue(key, out var label))
        {
            await label.SetMarkers(Array.Empty<SeriesMarkerPrice<long>>());
        }
    }

    /// <summary>
    /// How many bars past the last real candle a label marker is anchored - into the empty margin
    /// BuildDarkChartOptions' TimeScale.RightOffset reserves. lightweight-charts centers marker text on its
    /// anchor point (there's no text-alignment option on SeriesMarkerBase), so leading spaces in the text
    /// alone weren't enough to move the visible label clear of the line ("Textboxen zu weit links") - moving
    /// the anchor itself into that reserved whitespace is what actually creates a real gap after the line.
    /// </summary>
    private const int LabelOffsetBars = 3;

    /// <summary>
    /// Floats a small text label (via lightweight-charts' series-markers plugin) at an explicit
    /// (time, price) point - not lightweight-charts' built-in price-scale badge
    /// (SeriesOptionsCommon.Title/LastValueVisible), which sits in the axis gutter instead and was
    /// explicitly asked to be removed entirely. Callers decide placement (DEMA/VWAP: a few bars past their
    /// own last point and at their own last value; RSI: horizontally centered and pinned low in the pane;
    /// Checks: horizontally centered at their own row height) - see the three call sites. The plugin
    /// instance is created once per series key and reused (SetMarkers again) on every later update, same
    /// lazy-create-then-update pattern as the series dictionaries above.
    /// </summary>
    private async Task SetLabelMarkerAsync(string key, ISeriesApi<long> series, string text, Color color, long timeUnix, double price)
    {
        if (!_labelMarkerPlugins.TryGetValue(key, out var plugin))
        {
            plugin = await series.CreateSeriesMarkers(Array.Empty<SeriesMarkerPrice<long>>(), new SeriesMarkersOptions());
            _labelMarkerPlugins[key] = plugin;
        }

        if (!_settings.ShowIndicatorLabels)
        {
            await plugin.SetMarkers(Array.Empty<SeriesMarkerPrice<long>>());
            return;
        }

        await plugin.SetMarkers(
        [
            new SeriesMarkerPrice<long>
            {
                Time = timeUnix,
                Price = price,
                Position = SeriesMarkerPricePosition.AtPriceMiddle,
                Text = text,
                Color = color,
                Shape = SeriesMarkerShape.Circle,
                Size = 0
            }
        ]);
    }

    /// <summary>
    /// OrderPanel's current SL/TP, drawn as a coloured dashed line on the main candle series (red for SL,
    /// green for TP) via <see cref="ApplyOrderLevelAsync"/>. A stale update from OrderPanel one render
    /// behind an in-flight symbol switch would otherwise draw the PREVIOUS symbol's levels on the newly
    /// selected chart - treated the same as "panel closed" (null) rather than applied.
    /// </summary>
    private async Task OnOrderPanelLevelsChanged(OrderPanelLevels? levels)
    {
        var current = levels != null && levels.Symbol == SelectedSymbol ? levels : null;

        await ApplyOrderLevelAsync(isStopLoss: true, current is { SlEnabled: true }, current?.SlPrice ?? 0, current?.SlAmount ?? 0);
        await ApplyOrderLevelAsync(isStopLoss: false, current is { TpEnabled: true }, current?.TpPrice ?? 0, current?.TpAmount ?? 0);
    }

    /// <summary>
    /// The price line's own right-edge axis badge gets a real colored background with white text
    /// (PriceLineOptions.AxisLabelColor/AxisLabelTextColor) - confirmed this is the one place
    /// LightweightCharts.Blazor actually supports a colored background box. The floating label at the
    /// horizontal center of the chart (<see cref="SetOrderLevelMarkerAsync"/>) can only be colored TEXT
    /// (SeriesMarkerBase has no background-color property at all) - a custom HTML overlay would be needed
    /// for a literal box there too, explicitly not done here per an earlier confirmed choice to keep this
    /// simple and reuse the library's own existing marker mechanism (already used for RSI/Checks labels)
    /// rather than add a new, more fragile positioning mechanism.
    /// </summary>
    private async Task ApplyOrderLevelAsync(bool isStopLoss, bool show, double price, double amount)
    {
        if (_candleSeries == null)
        {
            return;
        }

        var key = isStopLoss ? OrderPanelSlMarkerKey : OrderPanelTpMarkerKey;

        if (!show)
        {
            if (isStopLoss && _slPriceLine != null)
            {
                await _candleSeries.RemovePriceLine(_slPriceLine);
                _slPriceLine = null;
            }
            else if (!isStopLoss && _tpPriceLine != null)
            {
                await _candleSeries.RemovePriceLine(_tpPriceLine);
                _tpPriceLine = null;
            }

            await ClearOrderLevelMarkerAsync(key);
            return;
        }

        var color = isStopLoss ? Color.Red : Color.Green;
        var options = new PriceLineOptions
        {
            Price = price,
            Color = color,
            LineWidth = 2,
            LineStyle = LineStyle.Dashed,
            AxisLabelVisible = true,
            AxisLabelColor = color,
            AxisLabelTextColor = Color.White,
            Title = isStopLoss ? "SL" : "TP"
        };

        if (isStopLoss)
        {
            if (_slPriceLine == null)
            {
                _slPriceLine = await _candleSeries.CreatePriceLine(options);
            }
            else
            {
                await _slPriceLine.ApplyOptions(options);
            }
        }
        else
        {
            if (_tpPriceLine == null)
            {
                _tpPriceLine = await _candleSeries.CreatePriceLine(options);
            }
            else
            {
                await _tpPriceLine.ApplyOptions(options);
            }
        }

        // eval.LossAmount/Gain are always non-negative magnitudes (see OrderCalculator) - the sign here is
        // purely presentational, matching "SL -50$"/"TP 100$".
        var centerTime = await GetVisibleCenterTimeAsync();
        var label = isStopLoss ? $"SL -{amount:0.##}$" : $"TP {amount:0.##}$";
        await SetOrderLevelMarkerAsync(key, label, color, centerTime.ToUnix(), price);
    }

    /// <summary>Same series-markers mechanism as <see cref="SetLabelMarkerAsync"/> (floating text at an
    /// explicit (time, price) point), kept as its own method rather than reusing that one directly: this
    /// must NOT be hidden by <see cref="ChartDisplaySettings.ShowIndicatorLabels"/> - a Stop-Loss/Take-Profit
    /// level is an order-panel concern, not an indicator, so the two toggles must stay independent.</summary>
    private async Task SetOrderLevelMarkerAsync(string key, string text, Color color, long timeUnix, double price)
    {
        if (_candleSeries == null)
        {
            return;
        }

        if (!_labelMarkerPlugins.TryGetValue(key, out var plugin))
        {
            plugin = await _candleSeries.CreateSeriesMarkers(Array.Empty<SeriesMarkerPrice<long>>(), new SeriesMarkersOptions());
            _labelMarkerPlugins[key] = plugin;
        }

        await plugin.SetMarkers(
        [
            new SeriesMarkerPrice<long>
            {
                Time = timeUnix,
                Price = price,
                Position = SeriesMarkerPricePosition.AtPriceMiddle,
                Text = text,
                Color = color,
                Shape = SeriesMarkerShape.Circle,
                Size = 0
            }
        ]);
    }

    private async Task ClearOrderLevelMarkerAsync(string key)
    {
        if (_labelMarkerPlugins.TryGetValue(key, out var plugin))
        {
            await plugin.SetMarkers(Array.Empty<SeriesMarkerPrice<long>>());
        }
    }

    /// <summary>
    /// The OpenTime of whichever candle currently sits at the horizontal center of the visible range - used
    /// to anchor labels that should sit centered in their pane (RSI, Checks) rather than at the right edge
    /// (DEMA/VWAP). Falls back to the last loaded candle if the time scale has no opinion yet (e.g. before
    /// the very first render has measured anything).
    /// </summary>
    private async Task<DateTime> GetVisibleCenterTimeAsync()
    {
        var fallback = _candles.Count > 0 ? _candles[^1].OpenTime : DateTime.UtcNow;
        if (_mainTimeScale == null || _candles.Count == 0)
        {
            return fallback;
        }

        var range = await _mainTimeScale.GetVisibleLogicalRange();
        if (range == null)
        {
            return fallback;
        }

        var centerIndex = Math.Clamp((int)Math.Round((range.From + range.To) / 2), 0, _candles.Count - 1);
        return _candles[centerIndex].OpenTime;
    }

    /// <summary>
    /// Checks live as their own pane (<see cref="ChartPane.Checks"/>) of the main chart now, just like
    /// MACD/RSI - each row a colored-point-marker line series created lazily here on first use.
    /// </summary>
    private async Task PushCheckDataAsync()
    {
        if (_mainChart == null || IndicatorProvider == null || SelectedSymbol == null)
        {
            return;
        }

        var checks = await IndicatorProvider.GetChecksAsync(SelectedSymbol, SelectedInterval, _candles);
        var level = 86;
        foreach (var check in checks)
        {
            var thisLevel = level;
            level -= 10;

            // Same reasoning as PushIndicatorDataAsync's per-series try/catch: one row's failure must not
            // cost the rest of the checks.
            try
            {
                await PushOneCheckAsync(check, thisLevel);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TradingChartPage] PushCheckDataAsync failed for '{check.DisplayName}': {ex}");
            }
        }
    }

    private async Task PushOneCheckAsync(CheckSeries check, int thisLevel)
    {
        if (_mainChart == null)
        {
            return;
        }

        _seriesPanes[check.DisplayName] = ChartPane.Checks;
        RegisterIndicatorEntry(check.DisplayName, check.DisplayName, "Checks");

        if (!_checkSeries.TryGetValue(check.DisplayName, out var series))
        {
            series = await AddSeriesOnPaneAsync(ChartPane.Checks, index => _mainChart.AddLineSeries(new LineStyleOptions
            {
                LineVisible = false,
                PointMarkersVisible = true,
                PointMarkersRadius = 3,
                CrosshairMarkerVisible = false,
                PriceLineVisible = false,
                LastValueVisible = false
            }, index));
            if (series == null)
            {
                return;
            }

            _checkSeries[check.DisplayName] = series;
        }

        var points = check.Points.ToArray();
        await series.SetData(points.Select(p => new LineData<long>
        {
            Time = p.Time.ToUnix(),
            Value = thisLevel,
            Color = GetColorForCheckValue(p.Value)
        }));

        if (points.Length > 0)
        {
            // Centered horizontally in the pane (not at the right edge like DEMA/VWAP/RSI) - Checks
            // already stack four rows close together by height, so a shared horizontal anchor keeps
            // them reading as one aligned block instead of four labels drifting independently.
            var centerTime = await GetVisibleCenterTimeAsync();
            await SetLabelMarkerAsync(check.DisplayName, series, check.DisplayName, Color.White, centerTime.ToUnix(), thisLevel);
        }
    }

    private async Task ApplyIndicatorVisibilityAsync()
    {
        foreach (var (key, series) in _lineIndicatorSeries)
        {
            await series.ApplyOptions(new LineStyleOptions { Visible = IsSeriesKeyVisible(key) });
        }

        foreach (var (key, series) in _baselineIndicatorSeries)
        {
            await series.ApplyOptions(new BaselineStyleOptions { Visible = IsSeriesKeyVisible(key) });
        }

        foreach (var (key, series) in _checkSeries)
        {
            await series.ApplyOptions(new LineStyleOptions { Visible = _settings.IsSeriesVisible(key) });
        }

        foreach (var (key, series) in _histogramIndicatorSeries)
        {
            await series.ApplyOptions(new HistogramStyleOptions { Visible = IsSeriesKeyVisible(key) });
        }
    }

    /// <summary>A pane is removed (see RemoveHiddenPanesAsync) once every series registered
    /// against it is individually hidden - there's no separate per-pane flag anymore now that visibility is
    /// per-series (see ChartDisplaySettings.HiddenSeriesKeys); the pane's own state is simply derived from
    /// its members. The Overlay pane (candles + DEMA/VWAP) never collapses via this path - it's excluded from
    /// secondaryPanes below since the candlesticks themselves always need to be visible.</summary>
    private bool PaneHasVisibleSeries(ChartPane pane) =>
        _seriesPanes.Any(kv => kv.Value == pane && IsSeriesKeyVisible(kv.Key));

    /// <summary>
    /// Sets the panes' proportions - the saved ones (<see cref="ChartDisplaySettings.PaneHeightFractions"/>, a
    /// manual resize captured by <see cref="CapturePaneHeightsIfChangedAsync"/>) or, without them, the candle pane
    /// half and the visible secondary panes splitting the other half - as lightweight-charts STRETCH FACTORS
    /// (chartInterop.js setPaneStretchFactors), not as pixel heights. Pixel heights failed twice: summed from the
    /// container they included the time axis and overshot, and IPaneApi.SetHeight() rescales every other pane, so
    /// setting them one after another left only the last one right; the 4 s poll then saved that as a "manual
    /// resize" and every interval switch moved the layout further (seen live: the TradingView pane grew from 25 %
    /// to 37 % in three switch rounds, the RSI pane shrank to 3 %, saved proportions never came back after a start).
    /// Stretch factors are exact, order-independent and kept by the library across resizes.
    /// Re-run on every indicator-visibility toggle and on the chart's own SizeChanged (window resize/
    /// fullscreen). _applyingPaneHeights guards against the poll reading mid-write.
    /// </summary>
    private async Task ApplyProportionalPaneHeightsAsync()
    {
        if (_mainChart == null || _applyingPaneHeights)
        {
            return;
        }

        _applyingPaneHeights = true;
        try
        {
            // Only the candle pane (nothing to split), or the library's pane list and _paneOrder disagree
            // (a create/remove mid-flight) - the next pass after the push that caused it fixes it up.
            var panes = await _mainChart.Panes();
            if (panes.Length < 2 || panes.Length != _paneOrder.Count)
            {
                return;
            }

            var secondaryPanes = _paneOrder.Skip(1).ToArray();
            var visibleSecondary = secondaryPanes.Where(PaneHasVisibleSeries).ToArray();
            var fractions = new double[_paneOrder.Count];

            // A manual resize was captured previously - restore exactly those proportions instead of the automatic
            // split, so a symbol/interval switch or an app restart doesn't discard sizing the user deliberately
            // set. Only trusted when it covers every pane visible right now - if the set of visible panes has
            // changed since (an indicator toggled off/on), the saved ratio means nothing sensible and the automatic
            // split takes over for this pass (the next poll captures a fresh ratio for the new layout). A saved
            // pane that no longer exists simply has no stretch factor - the others share its space.
            if (_settings.PaneHeightFractions.TryGetValue(nameof(ChartPane.Overlay), out var overlayFraction)
                && overlayFraction > 0
                && visibleSecondary.All(p => _settings.PaneHeightFractions.ContainsKey(p.ToString())))
            {
                fractions[0] = overlayFraction;
                foreach (var pane in visibleSecondary)
                {
                    fractions[_paneOrder.IndexOf(pane)] = _settings.PaneHeightFractions[pane.ToString()];
                }
            }
            else
            {
                fractions[0] = 0.5;
                foreach (var pane in visibleSecondary)
                {
                    fractions[_paneOrder.IndexOf(pane)] = 0.5 / visibleSecondary.Length;
                }

                if (visibleSecondary.Length == 0)
                {
                    fractions[0] = 1;
                }
            }

            // A pane without visible series is about to be removed (RemoveHiddenPanesAsync); until then it gets
            // the smallest share instead of a factor of 0.
            const double minimumFactor = 0.001;
            _interopModule ??= await JsRuntime.InvokeAsync<IJSObjectReference>("import", "./_content/CryptoManager.Net.Charts/chartInterop.js");
            await _interopModule.InvokeVoidAsync("setPaneStretchFactors",
                panes.Select(p => p.JsObjectReference).ToArray(),
                fractions.Select(f => Math.Max(f, minimumFactor)).ToArray());

            _paneLayoutPending = false;
        }
        catch (Exception ex)
        {
            // Reported live as pane.GetHeight() throwing a JsonException ("could not be converted to
            // System.Int32") when this runs very early - a pane that exists on the .NET side can apparently
            // still return a not-yet-numeric height from the JS side for a moment right after creation.
            // Called unconditionally from OnInitializedAsync (via ReloadDataAsync/PushAllDataAsync) before
            // OnAfterRenderAsync has necessarily run InitMainChartAsync, this used to be able to throw an
            // unhandled exception straight out of a component lifecycle method - which crashes the whole
            // render tree in Blazor, not just this one call. A missed pane-height pass here is harmless
            // (SizeChanged fires again once the chart's layout actually settles and re-triggers this).
            System.Diagnostics.Debug.WriteLine($"[TradingChartPage] ApplyProportionalPaneHeightsAsync failed: {ex}");
        }
        finally
        {
            _applyingPaneHeights = false;
        }
    }

    /// <summary>
    /// lightweight-charts has no event for "a pane separator was manually dragged", so the only way to
    /// notice a user-driven resize is to poll each pane's actual height every few seconds and see if it
    /// drifted from what's currently saved. Runs for the component's whole lifetime (stopped via disposing
    /// _paneHeightPollTimer in Dispose(), which makes WaitForNextTickAsync return false and end the loop -
    /// the same pattern AppChartDataProvider's own live-ticker poll uses).
    /// </summary>
    private void StartPaneHeightPolling() => _ = PollPaneHeightsAsync();

    private async Task PollPaneHeightsAsync()
    {
        _paneHeightPollTimer = new PeriodicTimer(TimeSpan.FromSeconds(4));
        while (await _paneHeightPollTimer.WaitForNextTickAsync())
        {
            if (_disposed || ChartHostLifecycle.IsShuttingDown)
            {
                break;
            }

            await CapturePaneHeightsIfChangedAsync();
        }
    }

    /// <summary>
    /// Reads back the 4 panes' actual current heights and, if they differ meaningfully from what's already
    /// saved, persists the new ratio - this is what "remembers a manual pane resize across app restarts"
    /// actually comes down to, since ApplyProportionalPaneHeightsAsync (the only other thing that ever calls
    /// SetHeight) restores exactly these saved fractions on the next load. Skipped while
    /// ApplyProportionalPaneHeightsAsync itself is mid-write (_applyingPaneHeights) so this never mistakes
    /// our own programmatic resize for a manual one.
    /// </summary>
    private async Task CapturePaneHeightsIfChangedAsync()
    {
        var fractions = await TryReadPaneHeightFractionsAsync();
        if (fractions == null)
        {
            return;
        }

        const double tolerance = 0.01;
        var changed = fractions.Any(kv =>
            !_settings.PaneHeightFractions.TryGetValue(kv.Key, out var existing) || Math.Abs(existing - kv.Value) > tolerance);

        if (changed)
        {
            _settings.PaneHeightFractions = fractions;
            _ = PersistSettingsAsync();
            System.Diagnostics.Debug.WriteLine(
                $"[TradingChartPage] Captured pane heights: {string.Join(", ", fractions.Select(kv => $"{kv.Key}={kv.Value:0.00}"))}");
        }
    }

    /// <summary>
    /// Same read as the periodic poll, but always saves (no change-tolerance gate) and - critically - AWAITS
    /// the actual file write instead of firing it and moving on. Called once from DisposeAsync as the app is
    /// closing: the periodic poll only runs every 4s and was reported live as still missing a resize made
    /// shortly before the user closed the app, so this exists specifically to give the last few seconds of
    /// activity one final, deliberate chance to be captured and durably written before the process exits -
    /// a fire-and-forget save at that point has no guarantee of ever completing.
    /// </summary>
    private async Task CapturePaneHeightsAndPersistNowAsync()
    {
        var fractions = await TryReadPaneHeightFractionsAsync();
        if (fractions == null)
        {
            return;
        }

        _settings.PaneHeightFractions = fractions;
        await PersistSettingsAsync();
    }

    /// <summary>
    /// IPaneApi.GetHeight() and IChartApiBase.PaneSize() both declare an int return type, but confirmed live
    /// (via the exact error both throw: "The JSON value could not be converted to System.Int32.
    /// Path: $.height") the underlying JS pane height is a genuine floating-point number - a real bug in the
    /// LightweightCharts.Blazor package itself (already the latest published version, so no upgrade fixes
    /// it), not something wrong on this side. IPaneApi implements IJsObjectWrapper, exposing the pane's own
    /// raw JsObjectReference - calling straight into that via chartInterop.js's getPaneHeight (a one-line
    /// JS function returning the same number without forcing it through .NET's int converter) sidesteps the
    /// broken typed wrapper entirely.
    /// </summary>
    private async Task<Dictionary<string, double>?> TryReadPaneHeightFractionsAsync()
    {
        // _paneLayoutPending: a pane was added or removed and the proportions are not re-applied yet - what the
        // panes show now is lightweight-charts' own interim split, not the user's (see the field).
        if (_mainChart == null || _applyingPaneHeights || _paneLayoutPending)
        {
            return null;
        }

        try
        {
            var panes = await _mainChart.Panes();
            if (panes.Length < 2 || panes.Length != _paneOrder.Count)
            {
                return null;
            }

            _interopModule ??= await JsRuntime.InvokeAsync<IJSObjectReference>("import", "./_content/CryptoManager.Net.Charts/chartInterop.js");

            var heights = new double[panes.Length];
            var total = 0.0;
            for (var i = 0; i < panes.Length; i++)
            {
                heights[i] = await _interopModule.InvokeAsync<double>("getPaneHeight", panes[i].JsObjectReference);
                total += heights[i];
            }

            if (total <= 0)
            {
                return null;
            }

            return _paneOrder
                .Select((pane, index) => (pane, index))
                .ToDictionary(x => x.pane.ToString(), x => heights[x.index] / total);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TradingChartPage] TryReadPaneHeightFractionsAsync failed: {ex}");
            return null;
        }
    }

    /// <summary>
    /// lightweight-charts renders to a <canvas> and has no idea about the host page's CSS/MudBlazor theme,
    /// so dark mode has to be set explicitly here - matches the app's own dark palette (AppTheme.Dark's
    /// #161a1c surface color) rather than the library's light-mode default.
    /// </summary>
    private static ChartOptions BuildDarkChartOptions() => new()
    {
        Crosshair = new CrosshairOptions { Mode = CrosshairMode.Normal },
        Layout = new LayoutOptions
        {
            Background = new SolidColor { Color = Color.FromArgb(0x16, 0x1a, 0x1c) },
            TextColor = Color.FromArgb(0xd0, 0xd4, 0xd8)
        },
        Grid = new GridOptions
        {
            VerticalLines = new GridLineOptions { Color = Color.FromArgb(0x23, 0x27, 0x2c) },
            HorizontalLines = new GridLineOptions { Color = Color.FromArgb(0x23, 0x27, 0x2c) }
        },
        // TimeVisible defaults to false in lightweight-charts, which was reported live as the time axis
        // always showing only dates ("immer nur Tage") no matter how far zoomed into a 1m/5m chart - with it
        // on, the axis automatically switches to showing time-of-day at fine zoom levels on its own (this is
        // built-in adaptive behavior, not something that needs per-interval configuration here). RightOffset
        // reserves a few bars of empty space to the right of the last candle - needed both so the chart
        // doesn't look flush-cramped against the price axis, and so the last-point labels (see
        // UpdateLastPointLabelAsync) have room to sit past the line's end instead of on top of it.
        TimeScale = new TimeScaleOptions { TimeVisible = true, SecondsVisible = false, RightOffset = 8 }
    };

    /// <summary>
    /// Ported from ChartV4's CheckLoadMoreHistoryAsync: triggers once the user has panned within
    /// LoadMoreThresholdBars of the left (oldest-loaded) edge, refetches an earlier+wider window, then
    /// restores the exact visible window via TimeScale's own GetVisibleRange/SetVisibleRange (a real time
    /// range, so it stays correct regardless of how many older bars just got prepended).
    /// </summary>
    private async Task CheckLoadMoreHistoryAsync(LogicalRange range)
    {
        // _isLoadingSymbol: a symbol/interval switch's own SetData moves the logical range too - seen live as
        // [0,1] when the view was scrolled far back before the switch. Loading history off that transient range
        // and then restoring it overrode ShowRecentRangeAsync's fresh view with a two-bar zoom.
        if (_isLoadingMoreHistory || _noMoreHistoryAvailable || _isLoadingSymbol || SelectedSymbol == null || _candles.Count == 0)
        {
            return;
        }

        if (range.From > LoadMoreThresholdBars)
        {
            return;
        }

        _isLoadingMoreHistory = true;
        // This handler is invoked from lightweight-charts' own JS-driven VisibleLogicalRangeChanged event,
        // not a native Blazor UI event - Blazor has no reason to re-render on its own just because this
        // delegate started running, so without this explicit render the corner "loading" badge would never
        // actually become visible before the fetch below completes and immediately flips the flag back off.
        SafeInvoke(StateHasChanged);
        try
        {
            var earliestLoaded = _candles.Min(x => x.OpenTime);
            var newStart = earliestLoaded - TimeSpan.FromTicks(SelectedInterval.Ticks * (DefaultCandleCount + 100));

            var generation = _reloadGeneration;
            var reloaded = await DataProvider.GetCandlesAsync(SelectedSymbol, SelectedInterval, newStart);

            // A symbol/interval switch started while this was fetching - these are the previous one's candles.
            if (generation != _reloadGeneration)
            {
                return;
            }

            if (reloaded.Count == 0 || reloaded.Min(x => x.OpenTime) >= earliestLoaded)
            {
                _noMoreHistoryAvailable = true;
                return;
            }

            var visibleRange = _mainTimeScale != null ? await _mainTimeScale.GetVisibleRange() : null;

            _candles = reloaded;
            await PushAllDataAsync();
            await EnsureLiveCandleSubscriptionAsync();

            if (visibleRange != null && _mainTimeScale != null)
            {
                await _mainTimeScale.SetVisibleRange(visibleRange);
            }
        }
        finally
        {
            // Runs on every exit path (success, the early "no more history" return, or an exception) so the
            // corner badge set by the render above never gets stuck showing after the flag's already reset.
            _isLoadingMoreHistory = false;
            SafeInvoke(StateHasChanged);
        }
    }

    /// <summary>
    /// Right-edge counterpart to <see cref="CheckLoadMoreHistoryAsync"/>: triggers once the user has panned
    /// within <see cref="LoadMoreThresholdBars"/> of the newest loaded bar. Most of the time this is a no-op
    /// (the live ticker subscription already keeps the last bar current bar-by-bar) - it only actually
    /// re-fetches when the newest loaded candle is stale by more than one interval, e.g. the app was
    /// backgrounded/suspended (common on mobile - timers don't run while backgrounded) and missed live
    /// ticks, or a symbol/interval switch handed back a cache read that was already behind "now". Unlike the
    /// history side there is no permanent "nothing more available" flag - newer data keeps arriving as time
    /// passes, so every trip back to the right edge re-checks rather than latching a one-time result.
    /// </summary>
    private async Task CheckLoadNewerDataAsync(LogicalRange range)
    {
        // Same _isLoadingSymbol guard as CheckLoadMoreHistoryAsync - a switch's own SetData must not trigger this.
        if (_isLoadingNewerData || _isLoadingSymbol || SelectedSymbol == null || _candles.Count == 0)
        {
            return;
        }

        if (range.To < _candles.Count - 1 - LoadMoreThresholdBars)
        {
            return;
        }

        var latestLoaded = _candles.Max(x => x.OpenTime);
        if (DateTime.UtcNow - latestLoaded < SelectedInterval * 2)
        {
            return;
        }

        _isLoadingNewerData = true;
        // Same reasoning as CheckLoadMoreHistoryAsync's own early render call - this is a JS-driven event
        // callback, not a native Blazor UI event, so nothing re-renders on its own otherwise.
        SafeInvoke(StateHasChanged);
        try
        {
            var generation = _reloadGeneration;
            var refreshed = await DataProvider.GetCandlesAsync(SelectedSymbol, SelectedInterval, latestLoaded);
            if (generation != _reloadGeneration)
            {
                return;
            }

            var newer = refreshed.Where(x => x.OpenTime > latestLoaded).ToArray();
            if (newer.Length == 0)
            {
                return;
            }

            var visibleRange = _mainTimeScale != null ? await _mainTimeScale.GetVisibleRange() : null;

            _candles = _candles.Concat(newer).ToList();
            await PushAllDataAsync();
            await EnsureLiveCandleSubscriptionAsync();

            if (visibleRange != null && _mainTimeScale != null)
            {
                await _mainTimeScale.SetVisibleRange(visibleRange);
            }
        }
        finally
        {
            _isLoadingNewerData = false;
            SafeInvoke(StateHasChanged);
        }
    }

    /// <summary>
    /// Streams the still-open candle live over <see cref="IChartDataProvider.SubscribeLiveTickerAsync"/>,
    /// applying each tick to the candlestick (and close-price line) series via ISeriesApi.Update - see
    /// ChartV4.razor.cs's EnsureLiveCandleSubscriptionAsync/OnLiveTickAsync for the original, unabridged
    /// version this was generalized from. Suspended in Heikin-Ashi mode since a live tick can't be turned
    /// into a Heikin-Ashi bar without IIndicatorDataProvider recomputing it - a documented gap, not a bug.
    /// </summary>
    private async Task EnsureLiveCandleSubscriptionAsync()
    {
        if (_candleSeries == null || SelectedSymbol == null || _candles.Count == 0 || _settings.ChartType == ChartDisplayType.HeikinAshi)
        {
            return;
        }

        if (_liveTickerSubscription != null && _liveSymbol == SelectedSymbol && _liveInterval == SelectedInterval)
        {
            await PushLiveCandleAsync();
            return;
        }

        _liveTickerSubscription?.Dispose();
        _liveTickerSubscription = null;
        var generation = ++_liveGeneration;

        _liveSymbol = SelectedSymbol;
        _liveInterval = SelectedInterval;

        var lastCandle = _candles.OrderBy(x => x.OpenTime).LastOrDefault();
        var nowBucket = FloorToInterval(DateTime.UtcNow, _liveInterval);

        if (lastCandle != null && lastCandle.OpenTime == nowBucket)
        {
            _liveCandleOpenTime = lastCandle.OpenTime;
            _liveOpen = (double)lastCandle.Open;
            _liveHigh = (double)lastCandle.High;
            _liveLow = (double)lastCandle.Low;
            _liveClose = (double)lastCandle.Close;
        }
        else
        {
            _liveCandleOpenTime = nowBucket;
            var seedPrice = lastCandle != null ? (double)lastCandle.Close : 0;
            _liveOpen = _liveHigh = _liveLow = _liveClose = seedPrice;
        }

        await PushLiveCandleAsync();

        var subscription = await DataProvider.SubscribeLiveTickerAsync(_liveSymbol,
            price => SafeInvoke(() => generation == _liveGeneration ? OnLiveTickAsync(price) : Task.CompletedTask));
        if (generation != _liveGeneration)
        {
            subscription.Dispose(); // another switch happened while subscribing - that one owns the live candle now
            return;
        }

        _liveTickerSubscription = subscription;
    }

    private async Task OnLiveTickAsync(decimal price)
    {
        // Seen live 2026-11-01: right after loading a SUIUSDT configuration on a BTCUSDT chart, a BTC tick still came
        // through and raised the last SUI candle's high to 77 983 (price scale up to 100 000). Until the new symbol's
        // subscription replaces the old one, a tick belongs to a symbol the chart no longer shows.
        if (_candleSeries == null || _liveInterval <= TimeSpan.Zero || _settings.ChartType == ChartDisplayType.HeikinAshi
            || _liveSymbol != SelectedSymbol || _liveInterval != SelectedInterval)
        {
            return;
        }

        var p = (double)price;
        if (p <= 0)
        {
            return;
        }

        var closeTime = _liveCandleOpenTime + _liveInterval;
        if (DateTime.UtcNow >= closeTime)
        {
            var closedCandleOpenTime = _liveCandleOpenTime;

            _liveCandleOpenTime = FloorToInterval(DateTime.UtcNow, _liveInterval);
            _liveOpen = _liveHigh = _liveLow = _liveClose = p;

            await ReconcileClosedCandleAsync(closedCandleOpenTime);
        }
        else
        {
            _liveHigh = Math.Max(_liveHigh, p);
            _liveLow = _liveLow > 0 ? Math.Min(_liveLow, p) : p;
            _liveClose = p;
        }

        await PushLiveCandleAsync();
    }

    /// <summary>
    /// How many of the most recently closed candles get re-fetched from the server on every candle close -
    /// not just the one that just closed. Reported live as "durch die Ticker werden die Kerzen nicht korrekt
    /// dargestellt": the OHLC tracked while a candle is still "live" comes purely from whatever ticks this
    /// client happened to see (AppChartDataProvider's live ticker is a ~7s poll, not a tick-by-tick feed - a
    /// real WebSocket ticker could still miss a brief spike between messages too), so it's not authoritative
    /// - and that inaccuracy isn't necessarily confined to the single latest bar (a missed reconnect window,
    /// a burst of skipped polls, etc. can leave more than one recent candle slightly off). Re-pulling a
    /// small trailing window every close corrects for that instead of trusting ticker-derived history
    /// indefinitely.
    /// </summary>
    private const int ReconcileTrailingCandleCount = 10;

    /// <summary>
    /// Once a candle's interval closes, re-fetch the last <see cref="ReconcileTrailingCandleCount"/> candles
    /// (and anything newer) from the server and replace them in <see cref="_candles"/>, then re-run
    /// PushAllDataAsync so both the candlestick AND every indicator/check recompute against the real
    /// values. This is also the answer to "do indicators get recomputed from live data" - before this, they
    /// did NOT: live ticks only ever called ISeriesApi.Update on the candlestick/close-line series directly,
    /// never touching _candles or re-running PushIndicatorDataAsync/PushCheckDataAsync at all, so every
    /// indicator stayed frozen at whatever it was computed from at the last full symbol/interval reload.
    /// They still don't update tick-by-tick (recomputing DEMA/MACD/RSI/VWAP/checks on every single tick
    /// would be wasteful for values that only really matter once a bar closes anyway) - now they refresh
    /// once per closed candle instead.
    /// </summary>
    private async Task ReconcileClosedCandleAsync(DateTime closedCandleOpenTime)
    {
        if (SelectedSymbol == null)
        {
            return;
        }

        try
        {
            var reconcileFrom = closedCandleOpenTime - SelectedInterval * (ReconcileTrailingCandleCount - 1);
            var refreshed = await DataProvider.GetCandlesAsync(SelectedSymbol, SelectedInterval, reconcileFrom);
            var authoritative = refreshed.Where(x => x.OpenTime >= reconcileFrom).ToArray();
            if (authoritative.Length == 0)
            {
                return;
            }

            var merged = _candles.Where(x => x.OpenTime < reconcileFrom).ToList();
            merged.AddRange(authoritative);
            _candles = merged;

            await PushAllDataAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TradingChartPage] ReconcileClosedCandleAsync failed: {ex}");
        }
    }

    private async Task PushLiveCandleAsync()
    {
        if (_candleSeries == null)
        {
            return;
        }

        await _candleSeries.Update(new CandlestickData<long>
        {
            Time = _liveCandleOpenTime.ToUnix(),
            Open = _liveOpen,
            High = _liveHigh,
            Low = _liveLow,
            Close = _liveClose
        });

        if (_lineSeries != null)
        {
            await _lineSeries.Update(new LineData<long> { Time = _liveCandleOpenTime.ToUnix(), Value = _liveClose });
        }
    }

    private static DateTime FloorToInterval(DateTime value, TimeSpan interval)
        => new(value.Ticks / interval.Ticks * interval.Ticks, DateTimeKind.Utc);

    private static Color GetColorForCheckValue(int value) => value switch
    {
        1 => Color.Green,
        -1 => Color.Red,
        -99 => Color.Black,
        _ => Color.LightGray
    };

    /// <summary>"#RRGGBB", or CSS-style "#RRGGBBAA" with alpha last.</summary>
    private static Color ParseColor(string hex)
    {
        hex = hex.TrimStart('#');
        var r = Convert.ToInt32(hex[..2], 16);
        var g = Convert.ToInt32(hex[2..4], 16);
        var b = Convert.ToInt32(hex[4..6], 16);
        var a = hex.Length >= 8 ? Convert.ToInt32(hex[6..8], 16) : 255;
        return Color.FromArgb(a, r, g, b);
    }
}
