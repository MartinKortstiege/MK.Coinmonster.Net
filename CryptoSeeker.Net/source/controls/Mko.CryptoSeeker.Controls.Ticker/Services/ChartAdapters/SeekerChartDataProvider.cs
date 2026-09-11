using CryptoManager.Net.Charts.Abstractions;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel.Enums;

namespace Mko.CryptoSeeker.Controls.Ticker.Services.ChartAdapters
{
    /// <summary>
    /// Implements the shared TradingChartPage's hard data dependency via the same services ChartV4 already
    /// uses: ISymbolDataService for the local-cache-backed candle pipeline, ISpotDataService's ticker
    /// WebSocket for live last-price. See SeekerIndicatorDataProvider for DEMA/MACD/RSI/checks/Heikin-Ashi.
    /// </summary>
    public class SeekerChartDataProvider : IChartDataProvider
    {
        private readonly ISymbolDataService _symbolData;
        private readonly ISpotDataService _spotData;

        public SeekerChartDataProvider(ISymbolDataService symbolData, ISpotDataService spotData)
        {
            _symbolData = symbolData;
            _spotData = spotData;
        }

        public async Task<IReadOnlyList<ChartCandle>> GetCandlesAsync(string symbol, TimeSpan interval, DateTime start, CancellationToken ct = default)
        {
            var candles = await _symbolData.GetSymbolPriceAsync(symbol, interval, start);
            return candles
                .OrderBy(x => x.OpenTime)
                .Select(x => new ChartCandle(x.OpenTime, x.OpenPrice ?? 0, x.HighPrice ?? 0, x.LowPrice ?? 0, x.ClosePrice ?? 0, x.Volume ?? 0))
                .ToArray();
        }

        public Task<IDisposable> SubscribeLiveTickerAsync(string symbol, Action<decimal> onLastPrice)
        {
            return _spotData.SubscribeTickerUpdates(symbol, tick => onLastPrice(tick.LastPrice), ExchangeEnum.None);
        }
    }
}
