using LightweightCharts.Blazor.Charts;
using LightweightCharts.Blazor.Customization.Chart;
using LightweightCharts.Blazor.Customization.Enums;
using LightweightCharts.Blazor.Customization.Series;
using LightweightCharts.Blazor.DataItems;
using LightweightCharts.Blazor.Models;
using LightweightCharts.Blazor.Series;
using LightweightCharts.Blazor.Utilities;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Dto;
using System.Drawing;

namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
	/// <summary>
	/// The TradingView indicator part of <see cref="ChartV4"/>.
	/// </summary>
	/// <remarks>
	/// The data comes from the CryptoManager server, not from TradingView directly - the server owns the
	/// account session, so credentials live in one process and the web UI and MAUI app will be able to show
	/// exactly the same values later. See doc/TradingView-Indikatoren-POC-Plan.md.
	///
	/// Two kinds of result have to be handled, because indicators differ in what they produce: a time series
	/// of plot values (rendered as lines in their own pane) and drawn price levels (rendered as horizontal
	/// price lines on the candle pane). "Liquidation Levels" has no time series at all, so a UI that only
	/// looked at the series would show an empty pane and nothing else.
	/// </remarks>
	public partial class ChartV4
	{
		private const int TradingViewPaneIndex = 3;

		/// <summary>The candle pane, i.e. the same pane <see cref="_candleSeries"/> lives on.</summary>
		private const int CandlePaneIndex = 0;

		/// <summary>
		/// Safety cap on how many "line"/"shapes" columns get rendered. Indicators declare far more than
		/// that (the Wellenanker has 43 columns - 6 line, 13 shapes, the rest colorer/alertcondition, which
		/// are filtered out entirely rather than counted here, see <see cref="PushTradingViewPlotsAsync"/>),
		/// so this only guards against a pathological script with an unreasonable number of real plots.
		/// </summary>
		private const int MaxTradingViewPlots = 20;

		/// <summary>
		/// How many drawn levels to put on the candle pane. "Liquidation Levels" returns several hundred;
		/// drawing them all would bury the candles, so only the ones nearest the last close are kept - which
		/// is also the only part anyone looks at. Each level is its own line series (see
		/// <see cref="PushTradingViewLevelsAsync"/>), so this also bounds how many interop round-trips a
		/// reload costs.
		/// </summary>
		private const int MaxTradingViewLevels = 120;

		private static readonly Color[] TradingViewPlotColors =
		[
			Color.FromArgb(0x2f, 0x7b, 0xf6),
			Color.FromArgb(0x00, 0xe6, 0x77),
			Color.FromArgb(0xff, 0x17, 0x44),
			Color.FromArgb(0xff, 0x98, 0x00)
		];

		/// <summary>
		/// The indicators offered in the dropdown. Ids and versions come from the phase 1 protocol
		/// recording (artifacts/tv-protocol); the three BitBullTrading scripts are invite-only and cannot be
		/// discovered through any TradingView API, so they are listed explicitly.
		/// </summary>
		private static readonly TradingViewIndicator[] TradingViewIndicators =
		[
			new("(keiner)", null, null),
			new("RSI (TradingView-Referenz)", "STD;RSI", "45.0"),
			new("Anker Indikator", "PUB;90a5affba81340beb6af7f362e0e475f", "2.0"),
			new("Wellenanker", "PUB;b348aa79a4b74c4a8b7ee143b1faa14e", "2.0"),
			new("Liquidation Levels", "PUB;182c0c2967c8473db70ef4b4cc4cb1dd", "1.0")
		];

		private TradingViewIndicator selectedTradingViewIndicator = TradingViewIndicators[0];
		private string? tradingViewStatus;
		private bool isLoadingTradingView;

		private readonly List<ISeriesApi<long>> _tradingViewPlotSeries = [];
		private readonly List<ISeriesApi<long>> _tradingViewLevelSeries = [];

		/// <summary>Hosts the combined marker set for every "shapes" plot column, since Lightweight Charts
		/// attaches markers to a series rather than letting them stand on their own.</summary>
		private ISeriesApi<long>? _tradingViewMarkerHost;

		/// <summary>
		/// Kept alive deliberately - <see cref="ISeriesApi{T}.CreateSeriesMarkers"/> returns the plugin
		/// handle that actually owns the drawn markers, and letting it go out of scope with nothing
		/// referencing it is an easy way for markers to silently never appear.
		/// </summary>
		private LightweightCharts.Blazor.Plugins.ISeriesMarkersPluginApi<long>? _tradingViewMarkerPlugin;

		/// <summary>An indicator the user can pick, or the "none" entry that clears the pane.</summary>
		/// <param name="Label">What the dropdown shows.</param>
		/// <param name="PineId">TradingView's script id, null for the "none" entry.</param>
		/// <param name="PineVersion">The version to pin, so a script update cannot silently change results.</param>
		public sealed record TradingViewIndicator(string Label, string? PineId, string? PineVersion);

		private async Task TradingViewIndicatorChange(object _) => await ReloadTradingViewStudyAsync();

		/// <summary>
		/// Bumped at the start of every <see cref="ReloadTradingViewStudyAsync"/> call and captured locally
		/// by that call - lets a call recognize once its awaited work comes back that a newer one has since
		/// started (symbol/timespan changed again while TradingView's own round-trip was still in flight) and
		/// bail out instead of clearing or overwriting what that newer call already put on the chart. Without
		/// this, switching coin or interval more than once in quick succession could leave the pane showing a
		/// stale symbol's data, or the two results interleaved, depending purely on which HTTP call happened
		/// to come back last.
		/// </summary>
		private int _tradingViewRequestVersion;

		/// <summary>
		/// Fetches the selected indicator for the current symbol and timespan and pushes it into the chart.
		/// </summary>
		private async Task ReloadTradingViewStudyAsync()
		{
			var requestVersion = ++_tradingViewRequestVersion;

			await ClearTradingViewAsync();

			if (selectedTradingViewIndicator.PineId is null || selectedWatchList is null || _mainChart is null)
			{
				tradingViewStatus = null;
				await InvokeAsync(StateHasChanged);
				return;
			}

			isLoadingTradingView = true;
			tradingViewStatus = "Lade Indikator...";
			await InvokeAsync(StateHasChanged);

			try
			{
				var result = await CryptoManagerApi.GetTradingViewStudyAsync(
					ToTradingViewSymbol(selectedWatchList.Symbol),
					selectedTimeSpan,
					selectedTradingViewIndicator.PineId,
					selectedTradingViewIndicator.PineVersion,
					countCandles);

				if (requestVersion != _tradingViewRequestVersion)
					return; // superseded by a newer reload - let that one's result stand instead.

				if (!result.Success || result.Data is null)
				{
					tradingViewStatus = result.Errors?.FirstOrDefault()?.Message ?? "Indikator konnte nicht geladen werden.";
					return;
				}

				await PushTradingViewStudyAsync(result.Data);
			}
			catch (Exception ex)
			{
				// The bridge talks to a third party over an undocumented protocol - a failure here must not
				// take the whole chart down, so it is reported in the status line instead.
				if (requestVersion == _tradingViewRequestVersion)
					tradingViewStatus = $"Fehler: {ex.Message}";
			}
			finally
			{
				if (requestVersion == _tradingViewRequestVersion)
				{
					isLoadingTradingView = false;
					await InvokeAsync(StateHasChanged);
				}
			}
		}

		/// <summary>
		/// CryptoSeeker's watchlist carries bare symbols ("BTCUSDT"); TradingView wants them qualified with
		/// the exchange.
		/// </summary>
		private static string ToTradingViewSymbol(string symbol) =>
			symbol.Contains(':') ? symbol : $"BINANCE:{symbol}";

		private async Task PushTradingViewStudyAsync(ApiTradingViewStudy study)
		{
			var plotNames = study.PlotNames.ToArray();
			var bars = study.Bars.ToArray();

			// Levels first, plots (and their shape markers) after: Lightweight Charts stacks later-added
			// series on top of earlier ones within a pane, and the signal markers need to sit above the
			// drawn-line clutter, not under it, to stay visible.
			var levels = await PushTradingViewLevelsAsync(study);
			var rendered = await PushTradingViewPlotsAsync(study, plotNames, bars);
			await EnsureTradingViewPaneHeightAsync();

			tradingViewStatus = BuildTradingViewStatus(study, bars.Length, rendered, levels);
		}

		/// <summary>
		/// Unlike the candle/MACD/RSI panes (0/1/2), which all exist from chart init and get an explicit
		/// height in <see cref="ApplyDefaultPaneHeightsAsync"/>, <see cref="TradingViewPaneIndex"/> (3) is
		/// created lazily by the first series added to it here - long after that one-time sizing pass has
		/// already run. Left alone, a pane with no explicit height renders at whatever sliver is left over
		/// once the other three panes claim their fixed pixel heights, which can be zero - the indicator's
		/// data loads and the status line reports it, but nothing is visible. Giving it the same height as
		/// MACD/RSI fixes that; harmless no-op if nothing landed in that pane (e.g. "Liquidation Levels",
		/// which only draws on the candle pane).
		/// </summary>
		private async Task EnsureTradingViewPaneHeightAsync()
		{
			if (_mainChart is null)
				return;

			var panes = await _mainChart.Panes();
			if (panes.Length > TradingViewPaneIndex)
			{
				await panes[TradingViewPaneIndex].SetHeight(160);
			}
		}

		/// <summary>
		/// Renders the indicator's time series the way TradingView itself renders each column, per
		/// <see cref="ApiTradingViewStudy.Plots"/> rather than by guessing from the title or emptiness:
		/// "line" columns become a line or area series (Pine style 4 = Area, everything else seen so far is
		/// a plain Line), "shapes" columns become sized markers (small/large dot, per Pine's own size
		/// keyword) instead of a line, and "colorer"/"alertcondition" columns are skipped entirely - a
		/// colorer only ever recolors another plot and has no series of its own, an alertcondition is a
		/// trigger, not a value.
		/// </summary>
		private async Task<List<string>> PushTradingViewPlotsAsync(
			ApiTradingViewStudy study,
			string[] plotNames,
			ApiTradingViewStudyBar[] bars)
		{
			var rendered = new List<string>();
			if (bars.Length == 0 || _mainChart is null)
				return rendered;

			var plots = study.Plots.ToArray();
			var values = bars.Select(bar => bar.Values.ToArray()).ToArray();
			var markers = new List<SeriesMarkerPrice<long>>();

			// A "colorer" plot carries no value of its own - each row of its column is a packed ARGB colour
			// that recolors its target plot (Wellenanker declares one colorer per line/area/shape column, so
			// "Welle Fläche"/"Geldfluss" etc. only look right when this per-bar colour is actually applied;
			// without it every column falls back to its single static default colour, which is why the whole
			// pane rendered flat blue before this). Looked up by the target's plot id, e.g. "plot_0".
			var colorerColumnByTargetId = plots
				.Select((p, index) => (p, index))
				.Where(x => x.p.Kind == "colorer" && x.p.ColorerTargetId is not null)
				.ToDictionary(x => x.p.ColorerTargetId!, x => x.index);

			for (var column = 0; column < plotNames.Length && rendered.Count < MaxTradingViewPlots; column++)
			{
				// No style metadata for this column (older cached metadata from before this existed, or a
				// column past what the script declared) - skip rather than guess.
				if (column >= plots.Length)
					continue;

				var plot = plots[column];

				if (plot.Kind is "colorer" or "alertcondition")
					continue;

				int? colorerColumn = colorerColumnByTargetId.TryGetValue(plot.Id, out var colorerColumnValue)
					? colorerColumnValue
					: null;

				if (plot.Kind == "shapes")
				{
					AddShapeMarkers(plot, bars, values, column, colorerColumn, markers);
					continue;
				}

				// Pine plot style 4 = Area, verified against Wellenanker's own metadata ("Welle Fläche",
				// "Geldfluss" both report plottype 4) - every other "line" column seen so far is style 0,
				// a plain Line. A Lightweight Charts Area series fills down to the bottom of the pane's
				// price scale, not to zero - wrong shape entirely for an oscillator that swings positive/
				// negative around zero (confirmed against TradingView's own rendering: both area plots hug
				// the zero gridline, colored per side, not a wedge running to the bottom of the pane). A
				// Baseline series is the correct match: it fills toward a configurable BaseValue and colors
				// each side independently. The data items are not interchangeable between series types
				// either - each series rejects any item type but its own at runtime (the earlier
				// "Area series only supports data items of type AreaData`1" crash) - so the point list has
				// to be built as whichever type this column's series actually is.
				var isBaseline = plot.LineStyle == 4;
				var (nearAlpha, farAlpha) = BaselineAlpha(plot.Title);
				var points = CollectPoints(bars, values, column, isBaseline, colorerColumn, nearAlpha, farAlpha);
				if (points.Count == 0)
					continue;

				var color = ToColor(plot.Color) ?? TradingViewPlotColors[rendered.Count % TradingViewPlotColors.Length];
				var lineWidth = plot.LineWidth is > 0 and <= 4 ? plot.LineWidth.Value : 1;

				ISeriesApi<long> series;
				if (isBaseline)
				{
					series = await _mainChart.AddBaselineSeries(new BaselineStyleOptions
					{
						BaseValue = new BaseValuePrice { Price = 0 },
						TopLineColor = color,
						TopFillColor1 = ScaleAlpha(color, nearAlpha),
						TopFillColor2 = ScaleAlpha(color, farAlpha),
						BottomLineColor = color,
						BottomFillColor1 = ScaleAlpha(color, farAlpha),
						BottomFillColor2 = ScaleAlpha(color, nearAlpha),
						LineWidth = lineWidth,
						// The default base line (light gray, solid) all but disappears on this control's
						// light chart background - dashed and darker matches TradingView's own zero-line.
						BaseLineVisible = true,
						BaseLineColor = Color.FromArgb(140, 90, 90, 90),
						BaseLineStyle = LineStyle.Dashed,
						// Wellenanker alone puts 6 of these series on one pane - with every one showing its
						// own coloured last-value tag (several of which land on near-identical values, e.g.
						// "Welle Fläche"/"Welle Schatten"), the stack of tags covers the whole right edge and
						// crowds out the plain round-number scale labels underneath, which is the actual
						// price scale a viewer needs to read values off the wave shape at all.
						PriceLineVisible = false,
						LastValueVisible = false
					}, TradingViewPaneIndex);
				}
				else
				{
					series = await _mainChart.AddLineSeries(
						new LineStyleOptions
						{
							Color = color,
							LineWidth = lineWidth,
							PriceLineVisible = false,
							LastValueVisible = false
						}, TradingViewPaneIndex);
				}

				await series.SetData(points);
				_tradingViewPlotSeries.Add(series);
				rendered.Add(plot.Title);
			}

			if (markers.Count > 0)
			{
				// Any series can host markers - a dedicated invisible line keeps their lifecycle independent
				// of whichever line/area plots happened to render this time. The plugin needs them in
				// ascending time order across the WHOLE set, not just within each shape column - markers were
				// appended column by column above, so without this sort the combined array goes backwards in
				// time at every column boundary and the plugin silently dropped all of them.
				markers.Sort((a, b) => a.Time.CompareTo(b.Time));

				_tradingViewMarkerHost = await _mainChart.AddLineSeries(
					new LineStyleOptions
					{
						LineVisible = false,
						LastPriceAnimation = LastPriceAnimationMode.Disabled,
						PriceLineVisible = false,
						LastValueVisible = false
					},
					TradingViewPaneIndex);

				// A series with no data of its own gives the markers plugin no real time points to anchor
				// to - a zero-value point per bar keeps the host invisible (LineVisible = false above) while
				// giving it the same time index as everything else on this pane.
				await _tradingViewMarkerHost.SetData(
					bars.Select(bar => new LineData<long> { Time = ToUnixSeconds(bar.Time), Value = 0 }));

				// The returned handle is what actually owns the drawn markers - keeping it only as a local
				// would let it go out of scope with nothing referencing it.
				_tradingViewMarkerPlugin = await _tradingViewMarkerHost.CreateSeriesMarkers(
					markers, new SeriesMarkersOptions());
				rendered.Add($"{markers.Count} Signalpunkte");
			}

			// Fixed reference lines at +/-45, requested as plain visual guides - AxisLabelVisible = false and
			// no Title keep them off the price scale entirely (see EnsureTradingViewPaneHeightAsync's remark
			// on why that scale has to stay uncluttered). Attached to whichever plot series rendered first,
			// so they get removed for free the next time ClearTradingViewAsync tears that series down - no
			// separate cleanup needed.
			if (_tradingViewPlotSeries.Count > 0)
			{
				var referenceHost = _tradingViewPlotSeries[0];
				foreach (var level in new[] { 45.0, -45.0 })
				{
					await referenceHost.CreatePriceLine(new PriceLineOptions
					{
						Price = level,
						Color = Color.FromArgb(140, 120, 120, 120),
						LineWidth = 2,
						LineStyle = LineStyle.Dashed,
						LineVisible = true,
						AxisLabelVisible = false,
						Title = string.Empty
					});
				}
			}

			return rendered;
		}

		/// <summary>Builds the point list as whichever data-item type the target series actually accepts -
		/// see the caller's remark on why a Baseline series cannot take <see cref="LineData{T}"/> - and, when
		/// <paramref name="colorerColumn"/> names one, applies that bar's per-row colour instead of the
		/// series' single static default. For a baseline point, both the top and bottom colours are set to
		/// the same per-bar colour: Lightweight Charts already picks top vs. bottom by comparing the value to
		/// BaseValue, so only whichever side this point actually falls on ever shows.</summary>
		private static List<ISeriesData<long>> CollectPoints(
			ApiTradingViewStudyBar[] bars,
			decimal?[][] values,
			int column,
			bool isBaseline,
			int? colorerColumn,
			double nearAlpha,
			double farAlpha)
		{
			var points = new List<ISeriesData<long>>();
			for (var row = 0; row < bars.Length; row++)
			{
				if (column >= values[row].Length || values[row][column] is not { } value)
					continue;

				var time = ToUnixSeconds(bars[row].Time);
				var barColor = ToBarColor(values[row], colorerColumn);

				points.Add(isBaseline
					? new BaselineData<long>
					{
						Time = time,
						Value = (double)value,
						TopLineColor = barColor,
						TopFillColor1 = barColor is { } top ? ScaleAlpha(top, nearAlpha) : null,
						TopFillColor2 = barColor is { } top2 ? ScaleAlpha(top2, farAlpha) : null,
						BottomLineColor = barColor,
						BottomFillColor1 = barColor is { } bottom ? ScaleAlpha(bottom, farAlpha) : null,
						BottomFillColor2 = barColor is { } bottom2 ? ScaleAlpha(bottom2, nearAlpha) : null
					}
					: new LineData<long> { Time = time, Value = (double)value, Color = barColor });
			}

			return points;
		}

		/// <summary>
		/// Fill opacity for a baseline-style plot, near its own line vs. near the zero baseline. Wellenanker
		/// declares "Welle Fläche" (the big wave body) and "Welle Schatten" ("shadow", a thin overlay) with
		/// the same reported default colour and per-bar colourer values - the only way left to tell them
		/// apart visually, matching TradingView's own contrast between a solid dark wave and a faint overlay,
		/// is to give them different opacity. Anything else (Geldfluss, or an unrecognised script) keeps the
		/// original middle-ground values.
		/// </summary>
		private static (double Near, double Far) BaselineAlpha(string title) => title switch
		{
			var t when t.Contains("Fläche", StringComparison.OrdinalIgnoreCase) => (0.85, 0.30),
			var t when t.Contains("Schatten", StringComparison.OrdinalIgnoreCase) => (0.30, 0.04),
			_ => (0.55, 0.12)
		};

		/// <summary>Scales a colour's own alpha by <paramref name="fraction"/>, keeping its hue - used to
		/// derive a Baseline series' fill shades from the same colour as its line, near-line vs. near-zero,
		/// instead of inventing an unrelated fill colour.</summary>
		private static Color ScaleAlpha(Color color, double fraction) =>
			Color.FromArgb((int)Math.Clamp(color.A * fraction, 0, 255), color.R, color.G, color.B);

		/// <summary>Decodes one row's colorer value (a packed ARGB int TradingView reports as a plain number,
		/// same encoding as <see cref="ToColor"/>'s series-level colours) into the colour to use for that
		/// point, or null to fall back to the series' own static colour (no colorer targets this column, or
		/// this particular row has no value).</summary>
		private static Color? ToBarColor(decimal?[] rowValues, int? colorerColumn) =>
			colorerColumn is { } column && column < rowValues.Length && rowValues[column] is { } raw
				? ToColor(unchecked((long)raw))
				: null;

		/// <summary>
		/// Turns one "shapes" column into markers positioned at its own value (Pine's <c>location.absolute</c>
		/// plotshape, which is how the Wellenanker's Long-/Short-Punkt family is declared) rather than above
		/// or below the candle - <see cref="SeriesMarkerPricePosition.AtPriceMiddle"/> centers the marker
		/// exactly on that value.
		/// </summary>
		private static void AddShapeMarkers(
			ApiTradingViewPlot plot,
			ApiTradingViewStudyBar[] bars,
			decimal?[][] values,
			int column,
			int? colorerColumn,
			List<SeriesMarkerPrice<long>> markers)
		{
			var defaultColor = ToColor(plot.Color) ?? Color.Gray;
			var shape = plot.ShapeStyle switch
			{
				"shape_arrowup" => SeriesMarkerShape.ArrowUp,
				"shape_arrowdown" => SeriesMarkerShape.ArrowDown,
				// Lightweight Charts has no diamond marker - square is the closest available shape, so
				// "Extrem Long/Short" (the two diamonds in Wellenanker) render as squares instead.
				"shape_diamond" => SeriesMarkerShape.Square,
				_ => SeriesMarkerShape.Circle
			};
			var size = ToMarkerSize(plot.Size);

			for (var row = 0; row < bars.Length; row++)
			{
				if (column >= values[row].Length || values[row][column] is not { } value)
					continue;

				markers.Add(new SeriesMarkerPrice<long>
				{
					Time = ToUnixSeconds(bars[row].Time),
					Price = (double)value,
					Position = SeriesMarkerPricePosition.AtPriceMiddle,
					Shape = shape,
					Size = size,
					Color = ToBarColor(values[row], colorerColumn) ?? defaultColor,
					Id = $"{plot.Id}-{row}",
					// Text defaults to null (not ""), and the JS renderer assumes it is always a string -
					// left unset, it crashes the whole chart with "Cannot read properties of null (reading
					// 'length')" as soon as it tries to lay out the marker.
					Text = string.Empty
				});
			}
		}

		/// <summary>
		/// Pine's marker size keywords, scaled relative to Lightweight Charts' own default (1.0) - this is
		/// the small-dot/big-dot-by-signal-strength distinction the real chart shows (e.g. a plain
		/// "Short-Punkt" next to a "Starker Short-Punkt" firing on the same bar reads as one noticeably
		/// bigger dot). The previous 0.5/1.0/1.5/2.0/2.5 ladder was too shallow a step to read as "stronger",
		/// especially since "Starker X-Punkt" (small) and "Extrem X" (also small) then rendered
		/// indistinguishably - widened so tiny stays a pinprick and each step up is clearly bigger, not just
		/// marginally so (Wellenanker only ever uses "tiny" and "small", but a script could declare any of
		/// the five).
		/// </summary>
		private static double ToMarkerSize(string? size) => size switch
		{
			"tiny" => 0.4,
			"small" => 1.2,
			"normal" => 1.8,
			"large" => 2.4,
			"huge" => 3.0,
			_ => 1.2
		};

		/// <summary>
		/// Renders drawn price levels as short line segments, bounded to the time range TradingView actually
		/// drew them over.
		/// </summary>
		/// <remarks>
		/// TradingView's own chart never draws these full-width (see the screenshots in
		/// temp/Cryptoseeker.docx) - "Liquidation Levels" is a heatmap of many short, differently coloured
		/// segments that start where the liquidation cluster was detected and mostly run to the right edge.
		/// A <see cref="PriceLineOptions"/> price line always spans the whole visible chart and carries an
		/// axis label, which is why the previous rendering looked like an evenly spaced ladder instead of a
		/// heatmap. A two-point line series per level reproduces the real shape instead.
		///
		/// Wellenanker also draws ~100-200 short <c>line.new()</c> objects on ITS OWN value scale (roughly
		/// -100..100), separate from these price levels - <see cref="IsIndicatorScaleLevel"/> once routed
		/// those onto the indicator's own pane, but rendered as-is they show up as a scatter of short
		/// diagonal red/green ticks that TradingView's own chart never actually displays prominently either
		/// (confirmed - the visible reference has none of them) - explicitly not what was wanted, so those are
		/// dropped entirely now rather than drawn. Only real, on-price-scale levels (e.g. "Liquidation
		/// Levels") still render.
		/// </remarks>
		private async Task<int> PushTradingViewLevelsAsync(ApiTradingViewStudy study)
		{
			if (_mainChart is null || kLines is null)
				return 0;

			var bars = kLines.ToArray();
			if (bars.Length == 0)
				return 0;

			var reference = (decimal?)bars[^1].ClosePrice ?? 0m;
			var firstBarTime = ToUnixSeconds(bars[0].OpenTime);
			var lastBarTime = ToUnixSeconds(bars[^1].OpenTime);
			var barIntervalSeconds = bars.Length > 1
				? lastBarTime - ToUnixSeconds(bars[^2].OpenTime)
				: 60;

			var priceLevels = study.Levels
				.Where(level => level.Kind is "Line" or "Box")
				.Where(level => level.Price > 0 && !IsIndicatorScaleLevel(level, reference))
				.OrderBy(level => Math.Abs(level.Price - reference))
				.Take(MaxTradingViewLevels)
				.ToArray();

			return await PushLevelSegmentsAsync(
				priceLevels, CandlePaneIndex, firstBarTime, lastBarTime, barIntervalSeconds, Color.Gray);
		}

		/// <summary>
		/// Whether a drawn level belongs to an indicator's own value scale rather than the traded symbol's
		/// price. No price level is ever drawn 100x away from the current price, so anything within 1% of
		/// the last close is real price data and anything further off by orders of magnitude cannot be -
		/// verified against Wellenanker (divergence lines roughly -100..100) vs. a BTCUSDT close in the tens
		/// of thousands.
		/// </summary>
		private static bool IsIndicatorScaleLevel(ApiTradingViewLevel level, decimal reference) =>
			reference > 0 && Math.Abs(level.Price) < reference * 0.01m;

		private async Task<int> PushLevelSegmentsAsync(
			ApiTradingViewLevel[] levels,
			int paneIndex,
			long firstBarTime,
			long lastBarTime,
			long barIntervalSeconds,
			Color fallbackColor)
		{
			if (_mainChart is null)
				return 0;

			foreach (var level in levels)
			{
				// TradingView leaves "To" unset when a level runs off the right edge of what was recorded,
				// which is most of them - they keep going until a fresher liquidation cluster replaces them.
				var from = level.From is { } fromUtc ? ToUnixSeconds(fromUtc) : firstBarTime;
				var to = level.To is { } toUtc ? ToUnixSeconds(toUtc) : lastBarTime;
				if (to <= from)
					to = from + barIntervalSeconds;

				var series = await _mainChart.AddLineSeries(new LineStyleOptions
				{
					Color = ToColor(level.Color) ?? fallbackColor,
					LineWidth = 1,
					PointMarkersVisible = false,
					CrosshairMarkerVisible = false,
					LastPriceAnimation = LastPriceAnimationMode.Disabled,
					// Each drawn level is its own short-lived series, not a live value - without these, every
					// one of them (Wellenanker alone draws ~100) adds its own full-width dashed "current
					// price" line plus a stacked last-value tag on the axis, burying the real price-scale
					// tick labels under the clutter (reported as "no markings on the scale at all").
					PriceLineVisible = false,
					LastValueVisible = false
				}, paneIndex);

				await series.SetData(
				[
					new LineData<long> { Time = from, Value = (double)level.Price },
					new LineData<long> { Time = to, Value = (double)(level.PriceTo ?? level.Price) }
				]);

				_tradingViewLevelSeries.Add(series);
			}

			return levels.Length;
		}

		private static long ToUnixSeconds(DateTime utc) =>
			new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

		private static string BuildTradingViewStatus(
			ApiTradingViewStudy study,
			int barCount,
			List<string> renderedPlots,
			int levelCount)
		{
			var parts = new List<string> { study.Description };

			if (renderedPlots.Count > 0)
			{
				parts.Add($"{barCount} Werte: {string.Join(", ", renderedPlots)}");
			}
			else if (barCount > 0)
			{
				// Bars exist but nothing got rendered from them - most likely either no plot style metadata
				// came back at all (stale TradingViewCache entry from before Plots existed, or the script
				// somehow declared none) or every column resolved to a kind nothing draws (colorer/
				// alertcondition only). Surfacing the raw counts here beats a silent "nothing happened",
				// since otherwise this looks identical to "the indicator legitimately has no plots".
				var plotCount = study.Plots.Count();
				var kinds = plotCount > 0
					? string.Join(",", study.Plots.Select(p => p.Kind).Distinct())
					: "keine Plot-Metadaten";
				parts.Add($"{barCount} Bars, aber 0 von {plotCount} Plots gerendert ({kinds})");
			}

			if (levelCount > 0)
				parts.Add($"{levelCount} Preisniveaus");

			if (renderedPlots.Count == 0 && barCount == 0 && levelCount == 0)
				parts.Add("keine darstellbaren Daten");

			return string.Join(" | ", parts);
		}

		/// <summary>Removes everything the previously selected indicator put on the chart.</summary>
		private async Task ClearTradingViewAsync()
		{
			if (_mainChart is not null)
			{
				foreach (var series in _tradingViewLevelSeries)
				{
					await _mainChart.RemoveSeries(series);
				}

				foreach (var series in _tradingViewPlotSeries)
				{
					await _mainChart.RemoveSeries(series);
				}

				if (_tradingViewMarkerHost is not null)
				{
					await _mainChart.RemoveSeries(_tradingViewMarkerHost);
					_tradingViewMarkerHost = null;
					_tradingViewMarkerPlugin = null;
				}
			}

			_tradingViewLevelSeries.Clear();
			_tradingViewPlotSeries.Clear();
		}

		/// <summary>
		/// TradingView reports colours as packed ARGB. Fully transparent entries are treated as "no colour"
		/// so the caller's default is used instead of an invisible line.
		/// </summary>
		private static Color? ToColor(long? argb)
		{
			if (argb is null)
				return null;

			var value = unchecked((uint)argb.Value);
			var alpha = (byte)(value >> 24);

			return alpha == 0
				? null
				: Color.FromArgb(alpha, (byte)(value >> 16), (byte)(value >> 8), (byte)value);
		}
	}
}
