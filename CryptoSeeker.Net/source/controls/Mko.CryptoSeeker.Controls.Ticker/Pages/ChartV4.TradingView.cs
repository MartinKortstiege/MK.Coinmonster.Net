using LightweightCharts.Blazor.Charts;
using LightweightCharts.Blazor.Customization.Series;
using LightweightCharts.Blazor.DataItems;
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

		/// <summary>
		/// How many plot lines the pane offers. Indicators declare far more (the Wellenanker has 43 columns,
		/// most of them colorers and markers), so the pane shows the first few that actually carry values
		/// rather than everything - this is a POC, not a full indicator renderer.
		/// </summary>
		private const int MaxTradingViewPlots = 4;

		/// <summary>
		/// How many drawn levels to put on the candle pane. "Liquidation Levels" returns several hundred;
		/// drawing them all would bury the candles, so only the ones nearest the last close are kept - which
		/// is also the only part anyone looks at.
		/// </summary>
		private const int MaxTradingViewLevels = 40;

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

		private readonly ISeriesApi<long>?[] _tradingViewPlotSeries = new ISeriesApi<long>?[MaxTradingViewPlots];
		private readonly List<IPriceLine<long>> _tradingViewLevelLines = [];

		/// <summary>An indicator the user can pick, or the "none" entry that clears the pane.</summary>
		/// <param name="Label">What the dropdown shows.</param>
		/// <param name="PineId">TradingView's script id, null for the "none" entry.</param>
		/// <param name="PineVersion">The version to pin, so a script update cannot silently change results.</param>
		public sealed record TradingViewIndicator(string Label, string? PineId, string? PineVersion);

		private async Task TradingViewIndicatorChange(object _) => await ReloadTradingViewStudyAsync();

		/// <summary>
		/// Fetches the selected indicator for the current symbol and timespan and pushes it into the chart.
		/// </summary>
		private async Task ReloadTradingViewStudyAsync()
		{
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
				tradingViewStatus = $"Fehler: {ex.Message}";
			}
			finally
			{
				isLoadingTradingView = false;
				await InvokeAsync(StateHasChanged);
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

			var rendered = await PushTradingViewPlotsAsync(study, plotNames, bars);
			var levels = await PushTradingViewLevelsAsync(study);

			tradingViewStatus = BuildTradingViewStatus(study, bars.Length, rendered, levels);
		}

		/// <summary>
		/// Renders the indicator's time series. Columns that are entirely empty, or that only carry a
		/// generated name, are skipped - they are the colorer and marker channels, which say nothing on
		/// their own.
		/// </summary>
		private async Task<List<string>> PushTradingViewPlotsAsync(
			ApiTradingViewStudy study,
			string[] plotNames,
			ApiTradingViewStudyBar[] bars)
		{
			var rendered = new List<string>();
			if (bars.Length == 0)
				return rendered;

			var values = bars.Select(bar => bar.Values.ToArray()).ToArray();

			for (var column = 0; column < plotNames.Length && rendered.Count < MaxTradingViewPlots; column++)
			{
				if (plotNames[column].StartsWith("plot_", StringComparison.Ordinal))
					continue;

				var points = new List<LineData<long>>();
				for (var row = 0; row < bars.Length; row++)
				{
					if (column >= values[row].Length || values[row][column] is not { } value)
						continue;

					points.Add(new LineData<long>
					{
						Time = new DateTimeOffset(bars[row].Time, TimeSpan.Zero).ToUnixTimeSeconds(),
						Value = (double)value
					});
				}

				if (points.Count == 0)
					continue;

				var index = rendered.Count;
				_tradingViewPlotSeries[index] ??= await _mainChart!.AddLineSeries(
					new LineStyleOptions { Color = TradingViewPlotColors[index], LineWidth = 1 },
					TradingViewPaneIndex);

				await _tradingViewPlotSeries[index]!.SetData(points);
				rendered.Add(plotNames[column]);
			}

			return rendered;
		}

		/// <summary>
		/// Renders drawn levels as horizontal price lines on the candle pane, keeping the ones closest to
		/// the last close.
		/// </summary>
		private async Task<int> PushTradingViewLevelsAsync(ApiTradingViewStudy study)
		{
			if (_candleSeries is null)
				return 0;

			var reference = (decimal?)kLines?.LastOrDefault()?.ClosePrice ?? 0m;

			var levels = study.Levels
				.Where(level => level.Kind is "Line" or "Box")
				.Where(level => level.Price > 0)
				.OrderBy(level => Math.Abs(level.Price - reference))
				.Take(MaxTradingViewLevels)
				.ToArray();

			foreach (var level in levels)
			{
				var line = await _candleSeries.CreatePriceLine(new PriceLineOptions
				{
					Price = (double)level.Price,
					Color = ToColor(level.Color) ?? Color.Gray,
					LineWidth = 1,
					Title = level.Text ?? string.Empty
				});

				_tradingViewLevelLines.Add(line);
			}

			return levels.Length;
		}

		private static string BuildTradingViewStatus(
			ApiTradingViewStudy study,
			int barCount,
			List<string> renderedPlots,
			int levelCount)
		{
			var parts = new List<string> { study.Description };

			if (renderedPlots.Count > 0)
				parts.Add($"{barCount} Werte: {string.Join(", ", renderedPlots)}");

			if (levelCount > 0)
				parts.Add($"{levelCount} Preisniveaus");

			if (renderedPlots.Count == 0 && levelCount == 0)
				parts.Add("keine darstellbaren Daten");

			return string.Join(" | ", parts);
		}

		/// <summary>Removes everything the previously selected indicator put on the chart.</summary>
		private async Task ClearTradingViewAsync()
		{
			if (_candleSeries is not null)
			{
				foreach (var line in _tradingViewLevelLines)
				{
					await _candleSeries.RemovePriceLine(line);
				}
			}

			_tradingViewLevelLines.Clear();

			for (var i = 0; i < _tradingViewPlotSeries.Length; i++)
			{
				if (_tradingViewPlotSeries[i] is { } series)
				{
					await series.SetData(Array.Empty<LineData<long>>());
				}
			}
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
