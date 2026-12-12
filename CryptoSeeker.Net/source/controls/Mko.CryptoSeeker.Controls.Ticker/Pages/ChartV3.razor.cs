using ApexCharts;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.DomainModel.Indicators;
using Mko.CryptoSeeker.Extensions;
using Radzen;
using Radzen.Blazor;
using static Mko.CryptoSeeker.DomainModel.GridBotConfig;

namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
	/// <summary>
	/// Refactored chart page with synchronized candle, MACD, RSI and check charts.
	/// </summary>
	public partial class ChartV3
	{
		[Parameter]
		public string? Symbol { get; set; }

		private ApexChart<Candle>? chartCandle;
		private ApexChart<Candle>? chartMacd;
		private ApexChart<Candle>? chartRsi;
		private ApexChart<Candle>? chartCheck;
		private RadzenSplitterPane? paneCandle;
		private RadzenSplitterPane? paneMacd;
		private RadzenSplitterPane? paneRsi;
		private RadzenSplitterPane? paneCheck;
		private ElementReference gridDiv;

		private IEnumerable<Candle>? kLines = [];
		private IEnumerable<WatchListEntry>? watchLists;
		private IEnumerable<WatchListEntry> watchListElements = [];

		private ApexChartOptions<Candle> optionsRsi = new();
		private ApexChartOptions<Candle> optionsCandle = new();
		private ApexChartOptions<Candle> optionsMacd = new();
		private ApexChartOptions<Candle> optionsCheck = new();
		private readonly YAxisLabels yAxisLabels = new() { MaxWidth = 50, MinWidth = 50 };
		private ApexPointSeries<Candle>? checkSeries;

		private WatchListEntry? selectedWatchList;
		private string selectedTimeSpan = "4h";
		private readonly List<string> timeSpans = DropDownItems.TimeSpans;

		private int chartCandleHeight = 400;
		private int chartMacdHeight = 200;
		private int chartRsiHeight = 200;
		private int chartCheckHeight = 200;
		private bool showOnlyRunning;
		private string? searchText;
		private bool showOnlyTop100;
		private bool orderByChecks;
		private int countCandles = 200;
		private bool resizePending;
		private bool isLoadingMoreHistory;
		private bool noMoreHistoryAvailable;

		private readonly ApexCharts.Tooltip toolTipTemplateData = new()
		{
			Custom = @"function({series, seriesIndex, dataPointIndex, w}) { var data = w.globals.initialSeries[seriesIndex].data[dataPointIndex]; return '<div><h3>' + data.x + '</h3></div>' }",
			Shared = true,
			FillSeriesColor = false
		};

		private readonly ApexCharts.Tooltip toolTipTemplateEmpty = new()
		{
			Custom = @"function({series, seriesIndex, dataPointIndex, w}) { return '<div></div>' }"
		};

		public string? SearchText
		{
			get => searchText;
			set => searchText = value?.ToUpper();
		}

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
				await ReloadKlines();
			}
		}

		protected override async Task OnAfterRenderAsync(bool firstRender)
		{
			if (!resizePending)
			{
				return;
			}

			resizePending = false;
			await ResizeCharts();
		}

		private async Task TimeSpanChange(object selectedObject)
		{
			await ReloadKlines();
		}

		private async Task SymbolChange(object selectedObject)
		{
			await ReloadKlines();
		}

		private async Task ReloadAsync()
		{
			ReloadWatchList();
			selectedWatchList ??= watchLists?.FirstOrDefault();

			if (selectedWatchList != null)
			{
				await ReloadKlines();
			}
		}

		private async Task ReloadKlines()
		{
			if (selectedWatchList == null)
			{
				return;
			}

			noMoreHistoryAvailable = false;

			var intervalMinutes = selectedTimeSpan.GetTimeSpanMinutes() * (countCandles + 100);
			kLines = (await SymbolData.GetSymbolPriceAsync(selectedWatchList.Symbol, selectedTimeSpan.GetTimeSpan(), DateTime.UtcNow.AddMinutes(-intervalMinutes)))
				.Where(x => x.GetValue<double?>(IndicatorTypeEnum.DEMA_20) != null && x.GetValue<double?>(IndicatorTypeEnum.DEMA_50) != null)
				.ToArray();

			ConfigureRsiChart();
			ConfigureCandleChart();
			ConfigureMacdChart();
			ConfigureCheckChart();

			resizePending = true;
			await InvokeAsync(StateHasChanged);
		}

		/// <summary>
		/// Called from OnScrolled/OnZoomed on all four synced charts. ApexCharts clamps panning/zooming to
		/// the currently loaded data range, so reaching that left edge shows up as the visible window's Min
		/// landing back on (or before) the oldest loaded candle. When that happens, re-fetch an earlier
		/// window from the server and redraw with the SAME visible range restored (Xaxis.Min/Max), so the
		/// view doesn't jump back out to the full, now-larger dataset - it just becomes possible to keep
		/// panning further left.
		/// </summary>
		private async Task CheckLoadMoreHistoryAsync(SelectionXAxis? xAxis)
		{
			if (xAxis?.Min == null || isLoadingMoreHistory || noMoreHistoryAvailable || selectedWatchList == null || kLines == null || !kLines.Any())
			{
				return;
			}

			var interval = selectedTimeSpan.GetTimeSpan();
			var visibleMin = DateTimeOffset.FromUnixTimeMilliseconds((long)xAxis.Min.Value).UtcDateTime;
			var earliestLoaded = kLines.Min(x => x.OpenTime);

			if (visibleMin > earliestLoaded + interval)
			{
				return;
			}

			isLoadingMoreHistory = true;
			try
			{
				var intervalMinutes = selectedTimeSpan.GetTimeSpanMinutes() * (countCandles + 100);
				var newStartDate = earliestLoaded.AddMinutes(-intervalMinutes);

				var reloaded = (await SymbolData.GetSymbolPriceAsync(selectedWatchList.Symbol, interval, newStartDate))
					.Where(x => x.GetValue<double?>(IndicatorTypeEnum.DEMA_20) != null && x.GetValue<double?>(IndicatorTypeEnum.DEMA_50) != null)
					.ToArray();

				if (reloaded.Length == 0 || reloaded.Min(x => x.OpenTime) >= earliestLoaded)
				{
					noMoreHistoryAvailable = true;
					return;
				}

				kLines = reloaded;

				ConfigureRsiChart();
				ConfigureCandleChart();
				ConfigureMacdChart();
				ConfigureCheckChart();
				ApplyVisibleRange(xAxis.Min.Value, xAxis.Max);

				await InvokeAsync(StateHasChanged);
			}
			finally
			{
				isLoadingMoreHistory = false;
			}
		}

		private void ApplyVisibleRange(decimal min, decimal? max)
		{
			foreach (var options in new[] { optionsCandle, optionsMacd, optionsRsi, optionsCheck })
			{
				options.Xaxis ??= new XAxis();
				options.Xaxis.Min = min;
				options.Xaxis.Max = max;
			}
		}

		private void ReloadWatchList()
		{
			if (!watchListElements.Any())
			{
				watchLists = [];
				return;
			}

			var filtered = watchListElements.Where(x => !x.Symbol.Contains("CURRENYPRICEIN"));

			if (showOnlyRunning)
			{
				filtered = filtered.Where(x => x.GridBotConfig?.BotStatus == BotStatusEnum.Running);
			}

			watchLists = showOnlyTop100 && orderByChecks
				? filtered.Where(x => x.Rank <= 100).OrderByDescending(x => x.CheckValue).ToArray()
				: filtered.OrderByDescending(x => x.CheckValue).ToArray();
		}

		private void ConfigureCheckChart()
		{
			// ApexCharts only discovers sibling charts to sync zoom/pan/tooltip with via Apex._chartInstances,
			// which a chart is registered into solely based on chart.id being set (see the JS lib's Core.render
			// - "config.chart.id && Apex._chartInstances.push(...)"). Group alone is not enough: without a
			// distinct Id here, getGroupedCharts()/getSyncedCharts() find nothing and every chart - including
			// mouse-wheel zoom, which syncs through the same _updateOptions() path as toolbar zoom/reset -
			// stays independent despite sharing the same Group.
			optionsCheck.Chart.Id = "chartV3Check";
			optionsCheck.Chart.Group = "MainCharts";
			optionsCheck.Yaxis =
			[
				new YAxis
				{
					SeriesName = "Check",
					DecimalsInFloat = 0,
					Labels = new YAxisLabels { Show = false, MinWidth = yAxisLabels.MinWidth, MaxWidth = yAxisLabels.MaxWidth }
				}
			];
			optionsCheck.Tooltip = toolTipTemplateEmpty;
			optionsCheck.Chart.Toolbar = CreatePanToolbar(show: false);
		}

		private void ConfigureMacdChart()
		{
			optionsMacd.Chart.Id = "chartV3Macd";
			optionsMacd.Chart.Group = "MainCharts";
			optionsMacd.Yaxis =
			[
				new YAxis
				{
					DecimalsInFloat = 5,
					Labels = yAxisLabels
				}
			];
			optionsMacd.Chart.Toolbar = CreatePanToolbar(show: false);
		}

		/// <summary>
		/// AutoSelected = Pan makes a plain left-mouse-button drag pan the chart instead of the default
		/// box-select-to-zoom. This only sets the chart's initial internal state (w.globals.panEnabled) - it's
		/// independent of Show, so it still applies with the toolbar hidden. Mouse-wheel zoom is a separate,
		/// always-on code path (Chart.Zoom.AllowMouseWheelZoom, default true) so it keeps working alongside
		/// drag-to-pan.
		/// </summary>
		/// <remarks>
		/// Tools must be populated explicitly (not left null) - ApexCharts computes panEnabled as
		/// "pan" === toolbar.autoSelected &amp;&amp; toolbar.tools.pan, and a null Tools object here previously
		/// serialized as a literal JSON null that clobbered the JS library's own tools defaults (all true) on
		/// merge, leaving tools.pan falsy and panEnabled stuck false regardless of AutoSelected.
		///
		/// KNOWN BUG (unresolved as of 2026-09-08): even with this AND the direct JS state override in
		/// index.html's window.chartApplyPanMode (wired to both OnMounted and OnUpdated on all four charts,
		/// via ApexCharts.getChartByID), left-mouse-drag still box-selects/zooms instead of panning in the
		/// running MAUI app - confirmed by the user after a full stop/rebuild/relaunch, ruling out a stale
		/// build. Root cause not yet found; suspects not yet checked: whether OnMounted/OnUpdated actually
		/// fire at all for this wrapper version (no console output was captured to confirm), whether
		/// getChartByID's id lookup is matching, or whether ApexCharts recomputes panEnabled from some other
		/// internal path after these hooks run. Needs a real WebView2 DevTools session (or a throwaway
		/// Blazor Server/WASM repro outside the MAUI shell) to actually observe w.globals.panEnabled and
		/// confirm which of these hooks fire, rather than more static/offline analysis of the bundled JS.
		/// </remarks>
		private static Toolbar CreatePanToolbar(bool show)
		{
			return new Toolbar
			{
				Show = show,
				AutoSelected = AutoSelected.Pan,
				Tools = new Tools { Pan = true, Zoom = true, Zoomin = true, Zoomout = true, Selection = true, Reset = true, Download = true }
			};
		}

		private void ConfigureRsiChart()
		{
			optionsRsi.Chart.Id = "chartV3Rsi";
			optionsRsi.Chart.Group = "MainCharts";
			optionsRsi.Annotations = new Annotations
			{
				Yaxis =
				[
					new AnnotationsYAxis { Y = 70, BorderColor = "blue" },
					new AnnotationsYAxis { Y = 50, BorderColor = "blue" },
					new AnnotationsYAxis { Y = 30, BorderColor = "blue" }
				]
			};
			optionsRsi.Yaxis =
			[
				new YAxis
				{
					SeriesName = "RSI",
					DecimalsInFloat = 2,
					Min = 0,
					Max = 100,
					Labels = yAxisLabels
				}
			];
			optionsRsi.Tooltip = toolTipTemplateData;
			optionsRsi.Chart.Toolbar = CreatePanToolbar(show: false);
		}

		private void ConfigureCandleChart()
		{
			if (kLines == null || !kLines.Any() || selectedWatchList == null)
			{
				return;
			}

			var margin = 0.005;
			var max = (double)kLines.Max(x => x.HighPrice);
			var min = (double)kLines.Min(x => x.LowPrice);

			optionsCandle = new ApexChartOptions<Candle>();
			optionsCandle.Chart.Id = "chartV3Candle";
			optionsCandle.Chart.Group = "MainCharts";
			optionsCandle.Chart.Toolbar = CreatePanToolbar(show: true);

			if (selectedWatchList.GridBotConfig != null)
			{
				optionsCandle.Annotations = new Annotations
				{
					Yaxis = new(),
					Xaxis = new()
				};

				optionsCandle.Annotations.Yaxis.Add(CreateYAxisAnnotation(selectedWatchList.GridBotConfig.Low, "Low", "green"));
				optionsCandle.Annotations.Yaxis.Add(CreateYAxisAnnotation(selectedWatchList.GridBotConfig.High, "High", "green"));

				if (selectedWatchList.GridBotConfig.BepPrice != null)
				{
					optionsCandle.Annotations.Yaxis.Add(CreateYAxisAnnotation(selectedWatchList.GridBotConfig.BepPrice, "Bep", "orange"));
				}

				if (selectedWatchList.GridBotConfig.StartDate != null)
				{
					optionsCandle.Annotations.Xaxis.Add(CreateXAxisAnnotation(selectedWatchList.GridBotConfig.StartDate, "Start Bot"));
				}

				if (selectedWatchList.GridBotConfig.EndDate != null)
				{
					optionsCandle.Annotations.Xaxis.Add(CreateXAxisAnnotation(selectedWatchList.GridBotConfig.EndDate, "End Bot"));

					if (selectedWatchList.GridBotConfig.BepPrice != 0 && selectedWatchList.GridBotConfig.CloseType == BotCloseTypeEnum.LimitOrder)
					{
						optionsCandle.Annotations.Yaxis.Add(CreateYAxisAnnotation(selectedWatchList.GridBotConfig.BepPrice, "Limit Sell", "red"));
					}
				}

				max = Math.Max(max, selectedWatchList.GridBotConfig.High);
				min = Math.Min(min, selectedWatchList.GridBotConfig.Low);
			}

			max += max * margin;
			min -= min * margin;

			optionsCandle.Yaxis =
			[
				new YAxis
				{
					Title = new AxisTitle { Text = "USDT" },
					SeriesName = "Candle",
					DecimalsInFloat = 5,
					ForceNiceScale = false,
					Max = max,
					Min = min,
					Labels = yAxisLabels
				}
			];

			optionsCandle.Tooltip = toolTipTemplateData;
		}

		private static AnnotationsXAxis CreateXAxisAnnotation(DateTime date, string text)
		{
			return new AnnotationsXAxis
			{
				Label = new Label
				{
					Text = text,
					Style = new Style { Background = "blue", Color = "white" }
				},
				X = (long)(date - new DateTime(1970, 1, 1)).TotalMilliseconds,
				BorderWidth = 1,
				StrokeDashArray = 0,
				BorderColor = "blue"
			};
		}

		private static AnnotationsYAxis CreateYAxisAnnotation(double yValue, string text, string color)
		{
			return new AnnotationsYAxis
			{
				Label = new Label
				{
					Text = $"{text} {yValue}",
					Style = new Style { Background = color, Color = "white" },
					Position = LabelPosition.Left
				},
				Y = yValue,
				BorderWidth = 1,
				BorderColor = color,
				StrokeDashArray = 0
			};
		}

		private async Task ResizeCharts()
		{
			if (paneCandle == null || paneMacd == null || paneRsi == null || paneCheck == null)
			{
				resizePending = true;
				return;
			}

			await ResizeCandleChart();
			await ResizeMacdChart();
			await ResizeRsiChart();
			await ResizeCheckChart();
		}

		private async Task ResizeCandleChart()
		{
			var rect = await GetRectangleAsync(paneCandle!);
			if (rect == null)
			{
				return;
			}

			chartCandleHeight = (int)rect.Height;
			if (chartCandle != null)
			{
				await chartCandle.UpdateOptionsAsync(false, false, true);
			}
		}

		private async Task ResizeMacdChart()
		{
			var rect = await GetRectangleAsync(paneMacd!);
			if (rect == null)
			{
				return;
			}

			chartMacdHeight = (int)rect.Height;
			if (chartMacd != null)
			{
				await chartMacd.UpdateOptionsAsync(false, false, true);
			}
		}

		private async Task ResizeRsiChart()
		{
			var rect = await GetRectangleAsync(paneRsi!);
			if (rect == null)
			{
				return;
			}

			chartRsiHeight = (int)rect.Height;
			if (chartRsi != null)
			{
				await chartRsi.UpdateOptionsAsync(false, false, true);
			}
		}

		private async Task ResizeCheckChart()
		{
			var rect = await GetRectangleAsync(paneCheck!);
			if (rect == null)
			{
				return;
			}

			chartCheckHeight = (int)rect.Height;
			if (chartCheck != null)
			{
				await chartCheck.UpdateOptionsAsync(false, false, true);
			}
		}

		private async Task<Model.ElementBoundingRectangle?> GetRectangleAsync(RadzenSplitterPane pane)
		{
			try
			{
				return await jsRuntime.InvokeAsync<Model.ElementBoundingRectangle>("window.getRectangle", pane.UniqueID);
			}
			catch (JSException)
			{
				return null;
			}
		}

		private async void OnResize(RadzenSplitterResizeEventArgs args)
		{
			await ResizeCharts();
		}

		private void OnCollapse(RadzenSplitterEventArgs args)
		{
		}

		private void OnExpand(RadzenSplitterEventArgs args)
		{
		}

		private async Task ClickCard(WatchListEntry watchListEntry)
		{
			selectedWatchList = watchListEntry;
			await ReloadKlines();
		}

		private string GetColorForBackgroundColor(WatchListEntry entry)
		{
			const string baseStyle = "height: 100%;width: 100%;";
			if (selectedWatchList != null && entry.Symbol == selectedWatchList.Symbol)
			{
				return $"{baseStyle}background-color:LightGrey";
			}

			return $"{baseStyle}background-color:White";
		}

		private static string GetColorForCheck(Candle kLine, CheckEnum checkName)
		{
			kLine.CheckValues.TryGetValue(checkName, out var check);
			return check switch
			{
				1 => "Green",
				-1 => "Red",
				-99 => "Black",
				_ => "LightGrey"
			};
		}

		private static string GetCheckName(CheckEnum check)
		{
			CheckDefinitions.Checks.TryGetValue(check, out CheckDefinition? checkDef);
			return checkDef?.Name ?? "???";
		}
	}
}
