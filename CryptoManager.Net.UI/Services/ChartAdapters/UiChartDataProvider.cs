using CryptoManager.Net.Charts.Abstractions;
using CryptoManager.Net.UI.Models.ApiModels.Response;
using CryptoManager.Net.UI.Services.Rest;
using CryptoManager.Net.UI.Services.Stream;

namespace CryptoManager.Net.UI.Services.ChartAdapters
{
    /// <summary>
    /// Implements the shared TradingChartPage's data contract via CryptoManager.Net's own REST API
    /// (KlineService) and its existing ticker WebSocket (StreamService) - no indicator/check computation,
    /// see UiWatchlistProvider and the (absent) IIndicatorDataProvider registration in Program.cs.
    /// </summary>
    public class UiChartDataProvider : IChartDataProvider
    {
        private static readonly Dictionary<TimeSpan, string> _intervals = new()
        {
            [TimeSpan.FromMinutes(1)] = "1m",
            [TimeSpan.FromMinutes(5)] = "5m",
            [TimeSpan.FromMinutes(15)] = "15m",
            [TimeSpan.FromMinutes(30)] = "30m",
            [TimeSpan.FromHours(1)] = "1h",
            [TimeSpan.FromHours(4)] = "4h",
            [TimeSpan.FromDays(1)] = "1d",
        };

        private readonly KlineService _klineService;
        private readonly StreamService _streamService;

        public UiChartDataProvider(KlineService klineService, StreamService streamService)
        {
            _klineService = klineService;
            _streamService = streamService;
        }

        public async Task<IReadOnlyList<ChartCandle>> GetCandlesAsync(string symbol, TimeSpan interval, DateTime start, CancellationToken ct = default)
        {
            if (!_intervals.TryGetValue(interval, out var intervalString))
            {
                return [];
            }

            IReadOnlyList<ChartCandle> candles = [];
            await _klineService.GetKlinesAsync(
                klines =>
                {
                    candles = klines.Select(x => new ChartCandle(x.OpenTime, x.OpenPrice, x.HighPrice, x.LowPrice, x.ClosePrice, x.Volume)).ToArray();
                    return Task.CompletedTask;
                },
                null,
                symbol,
                intervalString,
                startTime: start,
                limit: 1000); // server's real per-request cap (confirmed live: "Only 1000 klines can be
                              // retrieved per request" - KlinesController's own _maxLimit of 5000 doesn't
                              // match what the underlying exchange client actually allows per call). A
                              // single request is enough regardless of interval since TradingChartPage
                              // never asks for more than ~400 bars at once - pan-triggered reloads
                              // (CheckLoadMoreHistoryAsync) get older history via repeated calls with an
                              // earlier `start`, not a bigger limit.

            return candles;
        }

        public async Task<IDisposable> SubscribeLiveTickerAsync(string symbol, Action<decimal> onLastPrice)
        {
            await _streamService.SubscribeToTickerUpdatesAsync(symbol, ticker =>
            {
                if (ticker.LastPrice != null)
                {
                    onLastPrice(ticker.LastPrice.Value);
                }
            }, _ => { });

            return new TickerSubscription(_streamService, symbol);
        }

        private sealed class TickerSubscription : IDisposable
        {
            private readonly StreamService _streamService;
            private readonly string _symbolId;

            public TickerSubscription(StreamService streamService, string symbolId)
            {
                _streamService = streamService;
                _symbolId = symbolId;
            }

            public void Dispose() => _ = _streamService.UnsubscribeToTickerAsync(_symbolId);
        }
    }
}
