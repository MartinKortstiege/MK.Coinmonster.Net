using CoinMonsterMaui.Net.Data;
using CoinMonsterMaui.Net.Models;
using CoinMonsterMaui.Net.Services.Rest;
using CryptoManager.Net.Charts.Abstractions;

namespace CoinMonsterMaui.Net.Services.ChartAdapters
{
    /// <summary>A TradingView script offered in the chart's indicator menu. Version is pinned so a script
    /// update on TradingView's side cannot silently change what the chart shows.</summary>
    public sealed record TradingViewChartIndicator(string Key, string DisplayName, string PineId, string PineVersion);

    /// <summary>
    /// TradingView indicators for the live chart (TradingChartPage), switched on via
    /// <see cref="AppFeatures.TradingViewIndicators"/> and merged into <see cref="AppIndicatorDataProvider"/>'s
    /// own series. Each indicator is one entry in the "Indikatoren" menu (group "TradingView") and draws on
    /// its own pane of the SAME chart (<see cref="ChartPane.TradingView"/>) - not a separate chart control.
    /// </summary>
    /// <remarks>
    /// <para>A fetch is a real TradingView chart session on the server (seconds, not milliseconds), so it
    /// never blocks <see cref="GetSeriesAsync"/>: that returns whatever is already known right away - the
    /// in-memory result, else the last one persisted in <see cref="TradingViewIndicatorCache"/> - and starts a
    /// background fetch when that is missing or stale; <see cref="DataReady"/> then makes the chart re-pull.
    /// Stale means a newer candle than the last fetched bar (i.e. once per candle close, like the local
    /// indicators) or the chart having loaded more history than was fetched. Nothing is fetched while the
    /// indicator is hidden in the menu.</para>
    /// <para>Rendering follows the script's own plot metadata the way CryptoSeeker.Net's ChartV4.TradingView.cs
    /// worked out against the real TradingView chart: "line" plots with Pine style 4 are filled waves around
    /// zero (Baseline, not Area - an Area fills to the bottom of the pane), other "line" plots are lines,
    /// "shapes" become signal dots at their exact value, "colorer" columns recolour their target plot per bar,
    /// "alertcondition" columns are not drawn. The colours are TradingView's own, which are made for its dark
    /// theme and therefore sit well on this app's dark chart as they are.</para>
    /// </remarks>
    public class AppTradingViewChartIndicators
    {
        /// <summary>Only the Wellenanker for now - the other recorded BitBullTrading scripts (Anker Indikator,
        /// Liquidation Levels) draw mostly on the price scale and need their own rendering first. Ids from the
        /// protocol recording, see doc/TradingView-Indikatoren-POC-Plan.md.</summary>
        public static readonly TradingViewChartIndicator[] Indicators =
        [
            new("tv:wellenanker", "Wellenanker", "PUB;b348aa79a4b74c4a8b7ee143b1faa14e", "2.0"),
        ];

        private const string MenuGroup = "TradingView";

        /// <summary>Same default window the chart itself loads; the server's own upper limit is 5000.</summary>
        private const int MinBars = 300;
        private const int MaxBars = 5000;

        /// <summary>Safety cap on line/wave plots per script - the Wellenanker has 6.</summary>
        private const int MaxPlots = 20;

        /// <summary>A failed fetch (server has no TradingView session, TradingView down) is not retried on
        /// every chart push for the same symbol/interval - only after this long, or on a switch.</summary>
        private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(1);

        /// <summary>Plain visual guides at +/-45 on the wave, as on the reference chart.</summary>
        private static readonly double[] WaveReferenceLines = [45, -45];

        private const string FallbackColorHex = "#2962ff";

        private readonly TradingViewService _service;
        private readonly TradingViewIndicatorCache _cache;

        private readonly object _lock = new();
        private readonly Dictionary<string, LoadedStudy> _loaded = new();
        private readonly HashSet<string> _inFlight = new();
        private readonly Dictionary<string, DateTime> _failedAtUtc = new();
        private readonly Dictionary<string, string> _statusByIndicator = new();
        private string? _currentSymbol;
        private TimeSpan _currentInterval;
        private Func<string, bool> _isVisible = _ => true;

        public event Action<string?>? StatusChanged;
        public event Action? DataReady;

        public AppTradingViewChartIndicators(TradingViewService service, TradingViewIndicatorCache cache)
        {
            _service = service;
            _cache = cache;
        }

        public void SetVisibilityResolver(Func<string, bool> isVisible) => _isVisible = isVisible;

        public async Task<IReadOnlyList<IndicatorSeries>> GetSeriesAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles)
        {
            lock (_lock)
            {
                _currentSymbol = symbol;
                _currentInterval = interval;
            }

            var result = new List<IndicatorSeries>();
            foreach (var indicator in Indicators)
            {
                // Hidden or nothing to align to: still return a (dataless) series so the menu entry exists
                // to switch it back on - see IIndicatorVisibilityAware's remark.
                if (candles.Count == 0 || !_isVisible(indicator.Key))
                {
                    result.Add(SignalsSeries(indicator, [], []));
                    continue;
                }

                var loaded = GetLoaded(indicator, symbol, interval) ?? await LoadFromCacheAsync(indicator, symbol, interval, candles);
                var wantedBars = Math.Clamp(candles.Count, MinBars, MaxBars);
                if (NeedsFetch(loaded, candles, wantedBars))
                {
                    StartFetch(indicator, symbol, interval, wantedBars, candles[^1].OpenTime);
                }

                result.AddRange(loaded != null
                    ? loaded.Series.Select(x => ClipTo(x, candles[0].OpenTime))
                    : [SignalsSeries(indicator, [], [])]);
            }

            return result;
        }

        /// <summary>Compared against the candle the last fetch was made FOR, not TradingView's own newest
        /// bar: if TradingView lags the exchange by a bar (fallback exchange, a few seconds' delay at a candle
        /// close), comparing against its bar would refetch on every push - and every successful fetch
        /// triggers a push via DataReady, so that would loop.</summary>
        private static bool NeedsFetch(LoadedStudy? loaded, IReadOnlyList<ChartCandle> candles, int wantedBars) =>
            loaded == null
            || loaded.FromCache
            || candles[^1].OpenTime > loaded.FetchedForCandle
            || (candles[0].OpenTime < loaded.EarliestBarTime && wantedBars > loaded.RequestedBars);

        private LoadedStudy? GetLoaded(TradingViewChartIndicator indicator, string symbol, TimeSpan interval)
        {
            lock (_lock)
            {
                return _loaded.TryGetValue(indicator.Key, out var loaded) && loaded.Symbol == symbol && loaded.Interval == interval
                    ? loaded
                    : null;
            }
        }

        /// <summary>Only the current symbol/interval is kept in memory - switching back to an earlier one
        /// reads it from <see cref="TradingViewIndicatorCache"/> again, which is what makes it show instantly
        /// (also across app restarts) while the fresh fetch runs.</summary>
        private void StoreIfCurrent(TradingViewChartIndicator indicator, LoadedStudy loaded)
        {
            lock (_lock)
            {
                if (loaded.Symbol == _currentSymbol && loaded.Interval == _currentInterval)
                {
                    _loaded[indicator.Key] = loaded;
                }
            }
        }

        private async Task<LoadedStudy?> LoadFromCacheAsync(TradingViewChartIndicator indicator, string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles)
        {
            try
            {
                var script = await _cache.GetScriptAsync(indicator.PineId, indicator.PineVersion);
                if (script == null || script.Plots.Count == 0)
                {
                    return null;
                }

                var bars = await _cache.GetRangeAsync(symbol, interval, indicator.PineId, indicator.PineVersion, candles[0].OpenTime, candles[^1].OpenTime);
                if (bars.Count == 0)
                {
                    return null;
                }

                var loaded = Build(indicator, symbol, interval, script.Plots, bars, requestedBars: 0, fetchedForCandle: DateTime.MinValue, fromCache: true);
                StoreIfCurrent(indicator, loaded);
                return loaded;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AppTradingViewChartIndicators] Cache read failed for {indicator.DisplayName}: {ex}");
                return null;
            }
        }

        private void StartFetch(TradingViewChartIndicator indicator, string symbol, TimeSpan interval, int bars, DateTime latestCandle)
        {
            var requestKey = $"{indicator.Key}|{symbol}|{interval.Ticks}";
            lock (_lock)
            {
                if (_inFlight.Contains(requestKey) ||
                    (_failedAtUtc.TryGetValue(requestKey, out var failedAt) && DateTime.UtcNow - failedAt < RetryAfterFailure))
                {
                    return;
                }

                _inFlight.Add(requestKey);
            }

            _ = FetchAsync(indicator, symbol, interval, bars, latestCandle, requestKey);
        }

        private async Task FetchAsync(TradingViewChartIndicator indicator, string symbol, TimeSpan interval, int bars, DateTime latestCandle, string requestKey)
        {
            SetStatus(indicator, $"Lade TradingView-Indikator {indicator.DisplayName}...");
            try
            {
                ApiTradingViewStudy? study = null;
                string? error = null;
                await _service.GetStudyAsync(
                    s => { study = s; return Task.CompletedTask; },
                    e => { error = e; return Task.CompletedTask; },
                    TradingViewSymbols.ToTradingViewSymbol(symbol),
                    ChartIntervals.Strings.TryGetValue(interval, out var intervalKey) ? intervalKey : $"{(int)interval.TotalMinutes}",
                    indicator.PineId,
                    indicator.PineVersion,
                    bars);

                if (study == null)
                {
                    Fail(indicator, requestKey, error ?? "keine Daten");
                    return;
                }

                var fetchedBars = study.Bars.Select(b => new CachedTvBar(b.Time, b.Values.ToArray())).ToList();
                var plots = study.Plots.ToList();

                lock (_lock)
                {
                    _failedAtUtc.Remove(requestKey);
                }

                StoreIfCurrent(indicator, Build(indicator, symbol, interval, plots, fetchedBars, bars, latestCandle, fromCache: false));
                SetStatus(indicator, null);
                _ = PersistAsync(indicator, symbol, interval, study);

                bool isCurrent;
                lock (_lock)
                {
                    isCurrent = symbol == _currentSymbol && interval == _currentInterval;
                }

                if (isCurrent)
                {
                    DataReady?.Invoke();
                }
            }
            catch (Exception ex)
            {
                // Third party behind an undocumented protocol - whatever goes wrong must end up in the status
                // bar, never take the chart (or the local indicators next to it) down.
                System.Diagnostics.Debug.WriteLine($"[AppTradingViewChartIndicators] Fetch failed for {indicator.DisplayName}: {ex}");
                Fail(indicator, requestKey, ex.Message);
            }
            finally
            {
                lock (_lock)
                {
                    _inFlight.Remove(requestKey);
                }
            }
        }

        private void Fail(TradingViewChartIndicator indicator, string requestKey, string message)
        {
            lock (_lock)
            {
                _failedAtUtc[requestKey] = DateTime.UtcNow;
            }

            SetStatus(indicator, $"TradingView {indicator.DisplayName}: {message}");
        }

        /// <summary>Write-through, so the next symbol switch/app start can show the last known values
        /// immediately - and the same rows back the future backtesting feature (AppTradingViewIndicatorProvider).</summary>
        private async Task PersistAsync(TradingViewChartIndicator indicator, string symbol, TimeSpan interval, ApiTradingViewStudy study)
        {
            try
            {
                await _cache.UpsertBarsAsync(symbol, interval, indicator.PineId, indicator.PineVersion, study.Bars);
                await _cache.SetScriptAsync(indicator.PineId, indicator.PineVersion,
                    new CachedTvScript(study.Description, study.PlotNames.ToList(), study.Plots.ToList()));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AppTradingViewChartIndicators] Cache write failed for {indicator.DisplayName}: {ex}");
            }
        }

        private void SetStatus(TradingViewChartIndicator indicator, string? status)
        {
            string? combined;
            lock (_lock)
            {
                if (status == null)
                {
                    _statusByIndicator.Remove(indicator.Key);
                }
                else
                {
                    _statusByIndicator[indicator.Key] = status;
                }

                combined = _statusByIndicator.Count == 0 ? null : string.Join(" | ", _statusByIndicator.Values);
            }

            StatusChanged?.Invoke(combined);
        }

        private static LoadedStudy Build(
            TradingViewChartIndicator indicator,
            string symbol,
            TimeSpan interval,
            IReadOnlyList<ApiTradingViewPlot> plots,
            IReadOnlyList<CachedTvBar> bars,
            int requestedBars,
            DateTime fetchedForCandle,
            bool fromCache)
        {
            var toggle = ToggleFor(indicator);

            // A colorer's rows are packed ARGB values recolouring its target plot per bar ("Geldfluss" green
            // above / red below zero) - looked up by the target's plot id, e.g. "plot_4".
            var colorerColumnByTargetId = plots
                .Select((plot, index) => (plot, index))
                .Where(x => x.plot.Kind == "colorer" && x.plot.ColorerTargetId != null)
                .GroupBy(x => x.plot.ColorerTargetId!)
                .ToDictionary(g => g.Key, g => g.First().index);

            var series = new List<IndicatorSeries>();
            var markers = new List<IndicatorMarker>();

            for (var column = 0; column < plots.Count; column++)
            {
                var plot = plots[column];
                int? colorerColumn = colorerColumnByTargetId.TryGetValue(plot.Id, out var c) ? c : null;

                if (plot.Kind == "shapes")
                {
                    AddShapeMarkers(plot, bars, column, colorerColumn, markers);
                    continue;
                }

                if (plot.Kind != "line" || series.Count >= MaxPlots)
                {
                    continue;
                }

                var (nearLine, nearBase) = BaselineOpacity(plot.Title);
                var col = column;
                series.Add(new IndicatorSeries(
                    $"{indicator.Key}:{plot.Id}",
                    plot.Title,
                    ChartPane.TradingView,
                    ToHex(plot.Color) ?? FallbackColorHex,
                    bars.Select(b => (b.Time, ValueAt(b, col))).ToArray())
                {
                    Style = plot.LineStyle == 4 ? IndicatorSeriesStyle.Baseline : IndicatorSeriesStyle.Line,
                    PointColorsHex = colorerColumn is { } cc ? bars.Select(b => ColorAt(b, cc)).ToArray() : null,
                    LineWidth = plot.LineWidth is > 0 and <= 4 ? plot.LineWidth.Value : 1,
                    FillOpacityNearLine = nearLine,
                    FillOpacityNearBase = nearBase,
                    ShowLabel = false,
                    ReferenceLines = series.Count == 0 ? WaveReferenceLines : [],
                    Toggle = toggle
                });
            }

            // Added last so the dots sit on top of the wave and lines (later series draw over earlier ones).
            series.Add(SignalsSeries(indicator, bars, markers));

            return new LoadedStudy(
                symbol,
                interval,
                series,
                bars.Count > 0 ? bars[0].Time : DateTime.MaxValue,
                requestedBars,
                fetchedForCandle,
                fromCache);
        }

        /// <summary>
        /// Invisible host line carrying every "shapes" column's dots (markers attach to a series in
        /// lightweight-charts). A zero per bar gives the dots the same time index as the rest of the pane.
        /// Also doubles as the stand-in while hidden/loading - same key, so no stale series is left behind.
        /// </summary>
        private static IndicatorSeries SignalsSeries(TradingViewChartIndicator indicator, IReadOnlyList<CachedTvBar> bars, IReadOnlyList<IndicatorMarker> markers) =>
            new($"{indicator.Key}:signals", indicator.DisplayName, ChartPane.TradingView, FallbackColorHex,
                bars.Select(b => (b.Time, (double?)0)).ToArray())
            {
                LineVisible = false,
                ShowLabel = false,
                Markers = markers,
                Toggle = ToggleFor(indicator)
            };

        /// <summary>
        /// TradingView returns more bars than asked for (400 for 300), reaching further back than the loaded
        /// candles - drawn as-is they stretch the chart's shared time axis to the left and leave an empty strip
        /// in front of the candles on every pane. Clipped per call rather than once in Build, since the loaded
        /// candle range grows while the user pans back.
        /// </summary>
        private static IndicatorSeries ClipTo(IndicatorSeries series, DateTime from)
        {
            var skip = 0;
            while (skip < series.Points.Count && series.Points[skip].Time < from)
            {
                skip++;
            }

            if (skip == 0)
            {
                return series;
            }

            return series with
            {
                Points = series.Points.Skip(skip).ToArray(),
                PointColorsHex = series.PointColorsHex?.Skip(skip).ToArray(),
                Markers = series.Markers.Where(m => m.Time >= from).ToArray()
            };
        }

        private static IndicatorToggle ToggleFor(TradingViewChartIndicator indicator) => new(indicator.Key, indicator.DisplayName, MenuGroup);

        /// <summary>
        /// Pine's plotshape() with location.absolute (how the Wellenanker's Long-/Short-Punkt family is
        /// declared) - drawn exactly at the column's value. Lightweight Charts has no diamond, so
        /// "Extrem Long/Short" become squares.
        /// </summary>
        private static void AddShapeMarkers(ApiTradingViewPlot plot, IReadOnlyList<CachedTvBar> bars, int column, int? colorerColumn, List<IndicatorMarker> markers)
        {
            var defaultColor = ToHex(plot.Color) ?? "#808080";
            var shape = plot.ShapeStyle switch
            {
                "shape_arrowup" => IndicatorMarkerShape.ArrowUp,
                "shape_arrowdown" => IndicatorMarkerShape.ArrowDown,
                "shape_diamond" or "shape_square" => IndicatorMarkerShape.Square,
                _ => IndicatorMarkerShape.Circle
            };
            var size = MarkerSize(plot.Size);

            foreach (var bar in bars)
            {
                if (ValueAt(bar, column) is not { } value)
                {
                    continue;
                }

                var color = colorerColumn is { } cc ? ColorAt(bar, cc) : null;
                markers.Add(new IndicatorMarker(bar.Time, value, color ?? defaultColor, shape, size));
            }
        }

        /// <summary>Pine's size keywords relative to Lightweight Charts' default (1.0) - widened steps so a
        /// "Starker Punkt" (small) reads clearly bigger than a plain one (tiny), as on TradingView.</summary>
        private static double MarkerSize(string? size) => size switch
        {
            "tiny" => 0.4,
            "small" => 1.2,
            "normal" => 1.8,
            "large" => 2.4,
            "huge" => 3.0,
            _ => 1.2
        };

        /// <summary>
        /// "Welle Fläche" (the wave body) and "Welle Schatten" (a faint overlay) arrive with the same kind of
        /// colour - opacity is what tells them apart on TradingView: solid body, barely-there shadow.
        /// </summary>
        private static (double NearLine, double NearBase) BaselineOpacity(string title) => title switch
        {
            var t when t.Contains("Fläche", StringComparison.OrdinalIgnoreCase) => (0.85, 0.30),
            var t when t.Contains("Schatten", StringComparison.OrdinalIgnoreCase) => (0.30, 0.04),
            _ => (0.55, 0.12)
        };

        private static double? ValueAt(CachedTvBar bar, int column) =>
            column < bar.Values.Length && bar.Values[column] is { } value ? (double)value : null;

        private static string? ColorAt(CachedTvBar bar, int column) =>
            column < bar.Values.Length && bar.Values[column] is { } raw ? ToHex(unchecked((long)raw)) : null;

        /// <summary>TradingView's packed ARGB -> "#RRGGBBAA". Fully transparent counts as "no colour", so the
        /// caller's default applies instead of an invisible line.</summary>
        private static string? ToHex(long? argb)
        {
            if (argb is null)
            {
                return null;
            }

            var value = unchecked((uint)argb.Value);
            var alpha = (byte)(value >> 24);
            return alpha == 0 ? null : $"#{(byte)(value >> 16):x2}{(byte)(value >> 8):x2}{(byte)value:x2}{alpha:x2}";
        }

        private sealed record LoadedStudy(
            string Symbol,
            TimeSpan Interval,
            IReadOnlyList<IndicatorSeries> Series,
            DateTime EarliestBarTime,
            int RequestedBars,
            DateTime FetchedForCandle,
            bool FromCache);
    }
}
