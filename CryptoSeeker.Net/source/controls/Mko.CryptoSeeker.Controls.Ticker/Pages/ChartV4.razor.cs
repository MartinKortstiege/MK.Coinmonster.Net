using LightweightCharts.Blazor.Charts;
using LightweightCharts.Blazor.Customization.Chart;
using LightweightCharts.Blazor.Customization.Enums;
using LightweightCharts.Blazor.Customization.Series;
using LightweightCharts.Blazor.DataItems;
using LightweightCharts.Blazor.Models;
using LightweightCharts.Blazor.Models.Events;
using LightweightCharts.Blazor.Series;
using LightweightCharts.Blazor.Utilities;
using Microsoft.AspNetCore.Components;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.DomainModel.Indicators;
using Mko.CryptoSeeker.Extensions;
using System.Drawing;

namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
	/// <summary>
	/// ChartV4 POC: same page shape as <see cref="ChartV3"/> (RadzenSplitter with a chart area plus a
	/// watchlist grid, symbol/timespan dropdowns) but rendered with LightweightCharts.Blazor (TradingView's
	/// open-source Lightweight Charts) instead of Blazor-ApexCharts - see the LightweightCharts.Blazor
	/// PackageReference comment in the .csproj for why this is being evaluated. Candle/MACD/RSI live as
	/// native PANES of a single ChartComponent (like TradingView itself does), not as 3 separate synced
	/// chart instances - the library gives zoom/pan/crosshair sync BETWEEN a chart's own panes for free, so
	/// manual sync code is only needed between this main chart and the separate check-scatter chart. Scope
	/// is deliberately reduced from ChartV3 for this proof of concept: no GridBot annotations, no
	/// Bollinger/"only running" toggles. Unlike ChartV3, it DOES reload older history on pan (see
	/// <see cref="CheckLoadMoreHistoryAsync"/>) and stream the in-progress candle live over the ticker
	/// WebSocket (see <see cref="EnsureLiveCandleSubscriptionAsync"/>) - the MACD/RSI/check panes stay
	/// snapshot-only, since those require the server-side indicator pipeline to re-run per tick.
	/// </summary>
	public partial class ChartV4 : IDisposable
	{
		private static readonly CheckEnum[] CheckRows =
		[
			CheckEnum.RsiValueInRange,
			CheckEnum.MacdTrendLast10Candles,
			CheckEnum.MacdTrendChangeDirection,
			CheckEnum.MacdHistTrendLast10Candles
		];

		private const int MacdPaneIndex = 1;
		private const int RsiPaneIndex = 2;

		[Parameter]
		public string? Symbol { get; set; }

		private IEnumerable<Candle>? kLines = [];
		private IEnumerable<WatchListEntry>? watchLists;
		private IEnumerable<WatchListEntry> watchListElements = [];
		private WatchListEntry? selectedWatchList;
		private string selectedTimeSpan = "4h";
		private readonly List<string> timeSpans = DropDownItems.TimeSpans;
		private string? searchText;
		private readonly int countCandles = 200;

		public string? SearchText
		{
			get => searchText;
			set => searchText = value?.ToUpper();
		}

		private ChartComponent? _mainChart;
		private ChartComponent? _checkChart;

		private bool _initMainChart;
		private bool _initCheckChart;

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

		private ChartComponent? checkChart
		{
			get => _checkChart;
			set
			{
				if (_checkChart == value) return;
				_checkChart = value;
				_initCheckChart = true;
				StateHasChanged();
			}
		}

		private ITimeScaleApi<long>? _mainTimeScale;
		private ITimeScaleApi<long>? _checkTimeScale;
		private bool _syncingTimeScale;

		private ISeriesApi<long>? _candleSeries;
		private ISeriesApi<long>? _dema20Series;
		private ISeriesApi<long>? _dema50Series;
		private ISeriesApi<long>? _macdHistSeries;
		private ISeriesApi<long>? _macdSignalSeries;
		private ISeriesApi<long>? _macdTrendSeries;
		private ISeriesApi<long>? _rsi14Series;
		private ISeriesApi<long>? _rsi7Series;
		private readonly ISeriesApi<long>?[] _checkSeries = new ISeriesApi<long>?[CheckRows.Length];

		private bool isLoadingMoreHistory;
		private bool noMoreHistoryAvailable;

		private IDisposable? _liveTickerSubscription;
		private string? _liveSymbol;
		private TimeSpan _liveInterval;
		private DateTime _liveCandleOpenTime;
		private double _liveOpen;
		private double _liveHigh;
		private double _liveLow;
		private double _liveClose;

		protected override async Task OnInitializedAsync()
		{
			watchListElements = (await WatchList.LoadWatchlistAsync())
				.Where(x => !x.Symbol.Contains("CURRENYPRICEIN"))
				.OrderByDescending(x => x.CheckValue)
				.ToArray();

			ReloadWatchList();
			selectedWatchList = watchLists?.FirstOrDefault(x => x.Symbol == Symbol) ?? watchLists?.FirstOrDefault();

			if (selectedWatchList != null)
			{
				await ReloadKlinesAsync();
			}
		}

		protected override async Task OnAfterRenderAsync(bool firstRender)
		{
			await base.OnAfterRenderAsync(firstRender);

			if (_initMainChart) { _initMainChart = false; await InitMainChartAsync(); }
			if (_initCheckChart) { _initCheckChart = false; await InitCheckChartAsync(); }
		}

		private void ReloadWatchList()
		{
			watchLists = watchListElements.Any()
				? watchListElements.Where(x => !x.Symbol.Contains("CURRENYPRICEIN")).OrderByDescending(x => x.CheckValue).ToArray()
				: [];
		}

		private async Task SymbolChange(object _) => await ReloadKlinesAsync();

		private async Task TimeSpanChange(object _) => await ReloadKlinesAsync();

		private async Task ClickCard(WatchListEntry entry)
		{
			selectedWatchList = entry;
			await ReloadKlinesAsync();
		}

		private async Task ReloadKlinesAsync()
		{
			if (selectedWatchList == null)
			{
				return;
			}

			noMoreHistoryAvailable = false;

			var intervalMinutes = selectedTimeSpan.GetTimeSpanMinutes() * (countCandles + 100);
			kLines = (await SymbolData.GetSymbolPriceAsync(selectedWatchList.Symbol, selectedTimeSpan.GetTimeSpan(), DateTime.UtcNow.AddMinutes(-intervalMinutes)))
				.Where(x => x.GetValue<double?>(IndicatorTypeEnum.DEMA_20) != null && x.GetValue<double?>(IndicatorTypeEnum.DEMA_50) != null)
				.OrderBy(x => x.OpenTime)
				.ToArray();

			await PushDataIntoChartsAsync();
			await EnsureLiveCandleSubscriptionAsync();

			// The TradingView indicator is tied to symbol and timespan, so it has to follow both - see
			// ChartV4.TradingView.cs. Does nothing while "(keiner)" is selected.
			await ReloadTradingViewStudyAsync();

			await InvokeAsync(StateHasChanged);
		}

		public void Dispose()
		{
			_liveTickerSubscription?.Dispose();
		}

		/// <summary>
		/// Candle, MACD and RSI all live as native panes (0/1/2) of this one chart - see
		/// <see cref="MacdPaneIndex"/>/<see cref="RsiPaneIndex"/> and the paneIndex argument on each
		/// Add*Series call below. Layout.Panes.EnableResize turns on the library's own draggable separators
		/// between them (the TradingView-style drag handle the user asked for), and crosshair/zoom/pan sync
		/// between these three panes is automatic since they belong to the same chart - no manual wiring
		/// needed, unlike the check chart below which is a genuinely separate ChartComponent.
		/// </summary>
		private async Task InitMainChartAsync()
		{
			if (_mainChart == null)
			{
				return;
			}

			await _mainChart.InitializationCompleted;
			await _mainChart.ApplyOptions(new ChartOptions
			{
				Crosshair = new CrosshairOptions { Mode = CrosshairMode.Normal },
				Layout = new LayoutOptions
				{
					Panes = new LayoutPanesOptions { EnableResize = true, SeparatorColor = Color.LightGray }
				}
			});

			_candleSeries = await _mainChart.AddCandlestickSeries();
			_dema20Series = await _mainChart.AddLineSeries(new LineStyleOptions { Color = Color.FromArgb(0xfa, 0x05, 0x11), LineWidth = 1 });
			_dema50Series = await _mainChart.AddLineSeries(new LineStyleOptions { Color = Color.FromArgb(0x02, 0x0a, 0xfa), LineWidth = 1 });

			_macdHistSeries = await _mainChart.AddHistogramSeries(new HistogramStyleOptions { PriceLineVisible = false, LastValueVisible = false }, MacdPaneIndex);
			_macdSignalSeries = await _mainChart.AddLineSeries(new LineStyleOptions { Color = Color.FromArgb(0xfa, 0x05, 0x11), LineWidth = 1 }, MacdPaneIndex);
			_macdTrendSeries = await _mainChart.AddLineSeries(new LineStyleOptions { Color = Color.FromArgb(0x02, 0x0a, 0xfa), LineWidth = 1 }, MacdPaneIndex);

			_rsi14Series = await _mainChart.AddLineSeries(new LineStyleOptions { Color = Color.FromArgb(0xfa, 0x05, 0x11), LineWidth = 1 }, RsiPaneIndex);
			_rsi7Series = await _mainChart.AddLineSeries(new LineStyleOptions { Color = Color.FromArgb(0x03, 0x3d, 0xfc), LineWidth = 1 }, RsiPaneIndex);

			foreach (var level in new double[] { 70, 50, 30 })
			{
				await _rsi14Series.CreatePriceLine(new PriceLineOptions { Price = level, Color = Color.Blue, LineWidth = 1, Title = level.ToString() });
			}

			_mainTimeScale = await _mainChart.TimeScale();
			WireTimeScaleSync(_mainTimeScale);
			_mainChart.CrosshairMoved += (s, e) => OnCrosshairMoved(_mainChart, e);

			await PushCandleDataAsync();
			await PushMacdDataAsync();
			await PushRsiDataAsync();
			await _mainTimeScale.FitContent();
			await EnsureLiveCandleSubscriptionAsync();
			await ApplyDefaultPaneHeightsAsync();
		}

		/// <summary>
		/// Gives the candle pane roughly half the chart's height and splits the rest between MACD/RSI - just
		/// an initial ratio. EnableResize (set above) means the user can drag the pane separators to whatever
		/// they actually want from there, same as TradingView's own default layout.
		/// </summary>
		private async Task ApplyDefaultPaneHeightsAsync()
		{
			if (_mainChart == null)
			{
				return;
			}

			var panes = await _mainChart.Panes();
			if (panes.Length < 3)
			{
				return;
			}

			await panes[0].SetHeight(320);
			await panes[MacdPaneIndex].SetHeight(140);
			await panes[RsiPaneIndex].SetHeight(140);
		}

		private async Task InitCheckChartAsync()
		{
			if (_checkChart == null)
			{
				return;
			}

			await _checkChart.InitializationCompleted;

			for (var i = 0; i < CheckRows.Length; i++)
			{
				_checkSeries[i] = await _checkChart.AddLineSeries(new LineStyleOptions
				{
					LineVisible = false,
					PointMarkersVisible = true,
					PointMarkersRadius = 3,
					CrosshairMarkerVisible = false
				});
			}

			_checkTimeScale = await _checkChart.TimeScale();
			WireTimeScaleSync(_checkTimeScale);
			_checkChart.CrosshairMoved += (s, e) => OnCrosshairMoved(_checkChart, e);

			await PushCheckDataAsync();
			await _checkTimeScale.FitContent();
		}

		private void WireTimeScaleSync(ITimeScaleApi<long> timeScale)
		{
			timeScale.VisibleLogicalRangeChanged += async (s, e) => await OnTimeScaleChangedAsync(timeScale, e);
		}

		/// <summary>
		/// Only 2 chart instances need this now (main chart, check chart) - Candle/MACD/RSI sync with each
		/// other natively since they're panes of the same chart. _syncingTimeScale guards against the
		/// re-broadcast itself re-triggering the same event on the other chart (infinite loop).
		/// </summary>
		private async Task OnTimeScaleChangedAsync(ITimeScaleApi<long> source, LogicalRange range)
		{
			if (_syncingTimeScale)
			{
				return;
			}

			_syncingTimeScale = true;
			try
			{
				foreach (var timeScale in new[] { _mainTimeScale, _checkTimeScale })
				{
					if (timeScale != null && timeScale != source)
					{
						await timeScale.SetVisibleLogicalRange(range);
					}
				}
			}
			finally
			{
				_syncingTimeScale = false;
			}

			await CheckLoadMoreHistoryAsync(range);
		}

		/// <summary>
		/// Mirrors ChartV3's CheckLoadMoreHistoryAsync, but keyed off logical bar index (range.From, 0 = the
		/// oldest loaded bar) instead of ApexCharts' time-based Xaxis.Min, since that's what
		/// VisibleLogicalRangeChanged gives us. Triggers once the user has panned within
		/// LoadMoreThresholdBars of the left edge. Unlike V3 it restores the exact visible window afterwards
		/// via TimeScale's own GetVisibleRange/SetVisibleRange (a real time range), which stays correct
		/// regardless of how many older bars just got prepended - no need for V3's Xaxis.Min/Max bookkeeping.
		/// </summary>
		private const double LoadMoreThresholdBars = 10;

		private async Task CheckLoadMoreHistoryAsync(LogicalRange range)
		{
			if (isLoadingMoreHistory || noMoreHistoryAvailable || selectedWatchList == null || kLines == null || !kLines.Any())
			{
				return;
			}

			if (range.From > LoadMoreThresholdBars)
			{
				return;
			}

			isLoadingMoreHistory = true;
			try
			{
				var interval = selectedTimeSpan.GetTimeSpan();
				var earliestLoaded = kLines.Min(x => x.OpenTime);
				var intervalMinutes = selectedTimeSpan.GetTimeSpanMinutes() * (countCandles + 100);
				var newStartDate = earliestLoaded.AddMinutes(-intervalMinutes);

				var reloaded = (await SymbolData.GetSymbolPriceAsync(selectedWatchList.Symbol, interval, newStartDate))
					.Where(x => x.GetValue<double?>(IndicatorTypeEnum.DEMA_20) != null && x.GetValue<double?>(IndicatorTypeEnum.DEMA_50) != null)
					.OrderBy(x => x.OpenTime)
					.ToArray();

				if (reloaded.Length == 0 || reloaded.Min(x => x.OpenTime) >= earliestLoaded)
				{
					noMoreHistoryAvailable = true;
					return;
				}

				var visibleRange = _mainTimeScale != null ? await _mainTimeScale.GetVisibleRange() : null;

				kLines = reloaded;
				await PushDataIntoChartsAsync();
				await EnsureLiveCandleSubscriptionAsync();

				if (visibleRange != null)
				{
					foreach (var timeScale in new[] { _mainTimeScale, _checkTimeScale })
					{
						if (timeScale != null)
						{
							await timeScale.SetVisibleRange(visibleRange);
						}
					}
				}

				await InvokeAsync(StateHasChanged);
			}
			finally
			{
				isLoadingMoreHistory = false;
			}
		}

		private void OnCrosshairMoved(ChartComponent? source, MouseEventParams<long> e)
		{
			if (source == null)
			{
				return;
			}

			var targets = new[]
			{
				(Chart: _mainChart, Anchor: _candleSeries),
				(Chart: _checkChart, Anchor: _checkSeries.FirstOrDefault())
			};

			foreach (var (chart, anchor) in targets)
			{
				if (chart == null || chart == source)
				{
					continue;
				}

				if (e.Time.HasValue && anchor != null)
				{
					_ = chart.SetCrosshairPosition(0, e.Time.Value, anchor);
				}
				else
				{
					_ = chart.ClearCrosshairPosition();
				}
			}
		}

		private async Task PushDataIntoChartsAsync()
		{
			await PushCandleDataAsync();
			await PushMacdDataAsync();
			await PushRsiDataAsync();
			await PushCheckDataAsync();
		}

		private async Task PushCandleDataAsync()
		{
			if (_candleSeries == null || kLines == null)
			{
				return;
			}

			var candles = kLines.ToArray();
			await _candleSeries.SetData(candles.Select(x => new CandlestickData<long>
			{
				Time = x.OpenTime.ToUnix(),
				Open = (double)x.OpenPrice,
				High = (double)x.HighPrice,
				Low = (double)x.LowPrice,
				Close = (double)x.ClosePrice
			}));

			await _dema20Series!.SetData(candles
				.Where(x => x.GetValue<double?>(IndicatorTypeEnum.DEMA_20) != null)
				.Select(x => new LineData<long> { Time = x.OpenTime.ToUnix(), Value = x.GetValue<double?>(IndicatorTypeEnum.DEMA_20)!.Value }));

			await _dema50Series!.SetData(candles
				.Where(x => x.GetValue<double?>(IndicatorTypeEnum.DEMA_50) != null)
				.Select(x => new LineData<long> { Time = x.OpenTime.ToUnix(), Value = x.GetValue<double?>(IndicatorTypeEnum.DEMA_50)!.Value }));
		}

		/// <summary>
		/// Streams the still-open candle live over the existing ticker WebSocket (SpotDataService /
		/// CryptoManagerWebSocketClient - the server has no Kline-streaming topic, only Ticker) and applies
		/// each tick to the candlestick series via ISeriesApi.Update, which lightweight-charts treats as "add
		/// or replace the bar at this Time" - so repeated updates at the same bucket redraw the in-progress
		/// bar in place, and once the bucket's close time passes a fresh bar starts. Only the OHLC candle
		/// itself updates live; DEMA/MACD/RSI/checks stay as of the last full reload since recomputing those
		/// server-side per tick is out of scope for this POC (tracked as a known gap, still needs doing).
		/// </summary>
		private async Task EnsureLiveCandleSubscriptionAsync()
		{
			if (_candleSeries == null || selectedWatchList == null || kLines == null)
			{
				return;
			}

			var interval = selectedTimeSpan.GetTimeSpan();
			if (_liveTickerSubscription != null && _liveSymbol == selectedWatchList.Symbol && _liveInterval == interval)
			{
				// Already streaming this symbol/interval - just re-apply the in-progress bar in case a
				// SetData call (e.g. a pan-triggered history reload) just wiped it from the series.
				await PushLiveCandleAsync();
				return;
			}

			_liveTickerSubscription?.Dispose();
			_liveTickerSubscription = null;

			_liveSymbol = selectedWatchList.Symbol;
			_liveInterval = interval;

			var lastCandle = kLines.OrderBy(x => x.OpenTime).LastOrDefault();
			var nowBucket = FloorToInterval(DateTime.UtcNow, interval);

			if (lastCandle != null && lastCandle.OpenTime == nowBucket)
			{
				_liveCandleOpenTime = lastCandle.OpenTime;
				_liveOpen = (double)lastCandle.OpenPrice;
				_liveHigh = (double)lastCandle.HighPrice;
				_liveLow = (double)lastCandle.LowPrice;
				_liveClose = (double)lastCandle.ClosePrice;
			}
			else
			{
				_liveCandleOpenTime = nowBucket;
				var seedPrice = lastCandle != null ? (double)lastCandle.ClosePrice : 0;
				_liveOpen = _liveHigh = _liveLow = _liveClose = seedPrice;
			}

			await PushLiveCandleAsync();

			_liveTickerSubscription = await SpotData.SubscribeTickerUpdates(
				_liveSymbol,
				tick => _ = InvokeAsync(() => OnLiveTickAsync(tick)),
				selectedWatchList.Exchange);
		}

		private async Task OnLiveTickAsync(IMiniTick tick)
		{
			if (_candleSeries == null || _liveSymbol == null || tick.Symbol != _liveSymbol || _liveInterval <= TimeSpan.Zero)
			{
				return;
			}

			var price = (double)tick.LastPrice;
			if (price <= 0)
			{
				return;
			}

			var closeTime = _liveCandleOpenTime + _liveInterval;
			if (DateTime.UtcNow >= closeTime)
			{
				_liveCandleOpenTime = FloorToInterval(DateTime.UtcNow, _liveInterval);
				_liveOpen = _liveHigh = _liveLow = _liveClose = price;
			}
			else
			{
				_liveHigh = Math.Max(_liveHigh, price);
				_liveLow = _liveLow > 0 ? Math.Min(_liveLow, price) : price;
				_liveClose = price;
			}

			await PushLiveCandleAsync();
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
		}

		private static DateTime FloorToInterval(DateTime value, TimeSpan interval)
			=> new DateTime((value.Ticks / interval.Ticks) * interval.Ticks, DateTimeKind.Utc);

		private async Task PushMacdDataAsync()
		{
			if (_macdHistSeries == null || kLines == null)
			{
				return;
			}

			var candles = kLines.ToArray();

			await _macdHistSeries.SetData(candles
				.Where(x => x.GetValue<Macd>(IndicatorTypeEnum.MACD_12_26_9)?.MacdHistogram != null)
				.Select(x =>
				{
					var value = x.GetValue<Macd>(IndicatorTypeEnum.MACD_12_26_9)!.MacdHistogram!.Value;
					return new HistogramData<long>
					{
						Time = x.OpenTime.ToUnix(),
						Value = value,
						Color = value >= 0 ? Color.Green : Color.Red
					};
				}));

			await _macdSignalSeries!.SetData(candles
				.Where(x => x.GetValue<Macd>(IndicatorTypeEnum.MACD_12_26_9)?.MacdSignal != null)
				.Select(x => new LineData<long> { Time = x.OpenTime.ToUnix(), Value = x.GetValue<Macd>(IndicatorTypeEnum.MACD_12_26_9)!.MacdSignal!.Value }));

			await _macdTrendSeries!.SetData(candles
				.Where(x => x.GetValue<Macd>(IndicatorTypeEnum.MACD_12_26_9)?.MacdTrend != null)
				.Select(x => new LineData<long> { Time = x.OpenTime.ToUnix(), Value = x.GetValue<Macd>(IndicatorTypeEnum.MACD_12_26_9)!.MacdTrend!.Value }));
		}

		private async Task PushRsiDataAsync()
		{
			if (_rsi14Series == null || kLines == null)
			{
				return;
			}

			var candles = kLines.ToArray();

			await _rsi14Series.SetData(candles
				.Where(x => x.GetValue<double?>(IndicatorTypeEnum.RSI_14) != null)
				.Select(x => new LineData<long> { Time = x.OpenTime.ToUnix(), Value = x.GetValue<double?>(IndicatorTypeEnum.RSI_14)!.Value }));

			await _rsi7Series!.SetData(candles
				.Where(x => x.GetValue<double?>(IndicatorTypeEnum.RSI_7) != null)
				.Select(x => new LineData<long> { Time = x.OpenTime.ToUnix(), Value = x.GetValue<double?>(IndicatorTypeEnum.RSI_7)!.Value }));
		}

		private async Task PushCheckDataAsync()
		{
			if (kLines == null)
			{
				return;
			}

			var candles = kLines.ToArray();

			for (var i = 0; i < CheckRows.Length; i++)
			{
				var series = _checkSeries[i];
				if (series == null)
				{
					continue;
				}

				var check = CheckRows[i];
				var level = 86 - i * 10;

				await series.SetData(candles.Select(x => new LineData<long>
				{
					Time = x.OpenTime.ToUnix(),
					Value = level,
					Color = GetColorForCheck(x, check)
				}));
			}
		}

		private static Color GetColorForCheck(Candle candle, CheckEnum check)
		{
			candle.CheckValues.TryGetValue(check, out var value);
			return value switch
			{
				1 => Color.Green,
				-1 => Color.Red,
				-99 => Color.Black,
				_ => Color.LightGray
			};
		}

		private string GetColorForBackgroundColor(WatchListEntry entry)
		{
			const string baseStyle = "height: 100%;width: 100%;";
			return selectedWatchList != null && entry.Symbol == selectedWatchList.Symbol
				? $"{baseStyle}background-color:LightGrey"
				: $"{baseStyle}background-color:White";
		}
	}
}
