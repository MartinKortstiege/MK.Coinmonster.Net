using CryptoManager.Net.Charts.Abstractions;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.DomainModel.Indicators;

namespace Mko.CryptoSeeker.Controls.Ticker.Services.ChartAdapters
{
    /// <summary>
    /// Maps CryptoSeeker's NetTrader.Indicator pipeline (DEMA/MACD/RSI/checks/Heikin-Ashi, all computed by
    /// ISymbolDataService.GetSymbolPriceAsync and cached per WatchListEntry/Candle) onto the shared
    /// IIndicatorDataProvider contract. TradingChartPage only ever hands this <see cref="ChartCandle"/>
    /// DTOs (host-agnostic, no Indicators/CheckValues) - so each call here re-requests the same
    /// symbol/interval/range from ISymbolDataService to get the rich Candle objects back. That's a second
    /// call for the same range SeekerChartDataProvider already fetched, but it hits the same local cache
    /// (the whole point of reusing ISymbolDataService here), not a second network round trip.
    /// </summary>
    public class SeekerIndicatorDataProvider : IIndicatorDataProvider
    {
        private static readonly CheckEnum[] CheckRows =
        [
            CheckEnum.RsiValueInRange,
            CheckEnum.MacdTrendLast10Candles,
            CheckEnum.MacdTrendChangeDirection,
            CheckEnum.MacdHistTrendLast10Candles
        ];

        private readonly ISymbolDataService _symbolData;

        public SeekerIndicatorDataProvider(ISymbolDataService symbolData)
        {
            _symbolData = symbolData;
        }

        public async Task<IReadOnlyList<IndicatorSeries>> GetIndicatorsAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles)
        {
            var richCandles = await LoadRichCandlesAsync(symbol, interval, candles);

            return
            [
                BuildLineSeries(richCandles, "dema20", "DEMA 20", ChartPane.Overlay, "#fa0511", c => c.GetValue<double?>(IndicatorTypeEnum.DEMA_20)),
                BuildLineSeries(richCandles, "dema50", "DEMA 50", ChartPane.Overlay, "#020afa", c => c.GetValue<double?>(IndicatorTypeEnum.DEMA_50)),
                BuildLineSeries(richCandles, "macdSignal", "MACD Signal", ChartPane.Macd, "#fa0511", c => c.GetValue<Macd>(IndicatorTypeEnum.MACD_12_26_9)?.MacdSignal),
                BuildLineSeries(richCandles, "macdTrend", "MACD", ChartPane.Macd, "#020afa", c => c.GetValue<Macd>(IndicatorTypeEnum.MACD_12_26_9)?.MacdTrend),
                BuildHistogramSeries(richCandles, "macdHist", "MACD Histogram", c => c.GetValue<Macd>(IndicatorTypeEnum.MACD_12_26_9)?.MacdHistogram),
                BuildLineSeries(richCandles, "rsi14", "RSI 14", ChartPane.Rsi, "#fa0511", c => c.GetValue<double?>(IndicatorTypeEnum.RSI_14)),
                BuildLineSeries(richCandles, "rsi7", "RSI 7", ChartPane.Rsi, "#033dfc", c => c.GetValue<double?>(IndicatorTypeEnum.RSI_7)),
            ];
        }

        public async Task<IReadOnlyList<CheckSeries>> GetChecksAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles)
        {
            var richCandles = await LoadRichCandlesAsync(symbol, interval, candles);

            return CheckRows.Select(check =>
            {
                CheckDefinitions.Checks.TryGetValue(check, out var definition);
                var points = richCandles
                    .Select(c => (c.OpenTime, c.CheckValues.TryGetValue(check, out var value) ? value : 0))
                    .ToArray();

                return new CheckSeries(definition?.Name ?? check.ToString(), points);
            }).ToArray();
        }

        public async Task<IReadOnlyList<ChartCandle>?> GetHeikinAshiAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles)
        {
            var richCandles = await LoadRichCandlesAsync(symbol, interval, candles);

            var result = new List<ChartCandle>();
            foreach (var candle in richCandles)
            {
                var hama = candle.GetValue<Hama>(IndicatorTypeEnum.HAMA_20);
                if (hama?.Open == null || hama.Close == null || hama.High == null || hama.Low == null)
                {
                    continue;
                }

                result.Add(new ChartCandle(candle.OpenTime, (decimal)hama.Open.Value, (decimal)hama.High.Value, (decimal)hama.Low.Value, (decimal)hama.Close.Value, candle.Volume ?? 0));
            }

            return result.Count > 0 ? result : null;
        }

        private async Task<Candle[]> LoadRichCandlesAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles)
        {
            if (candles.Count == 0)
            {
                return [];
            }

            var start = candles.Min(x => x.OpenTime);
            var result = await _symbolData.GetSymbolPriceAsync(symbol, interval, start);
            return result.OrderBy(x => x.OpenTime).ToArray();
        }

        private static IndicatorSeries BuildLineSeries(IEnumerable<Candle> candles, string key, string displayName, ChartPane pane, string colorHex, Func<Candle, double?> selector)
        {
            var points = candles.Select(c => (c.OpenTime, selector(c))).ToArray();
            return new IndicatorSeries(key, displayName, pane, colorHex, points);
        }

        private static IndicatorSeries BuildHistogramSeries(IEnumerable<Candle> candles, string key, string displayName, Func<Candle, double?> selector)
        {
            var points = candles.Select(c => (c.OpenTime, selector(c))).ToArray();
            return new IndicatorSeries(key, displayName, ChartPane.Macd, "#888888", points, IsHistogram: true);
        }
    }
}
