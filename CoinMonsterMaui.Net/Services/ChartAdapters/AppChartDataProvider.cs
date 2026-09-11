using CoinMonsterMaui.Net.Data;
using CoinMonsterMaui.Net.Models;
using CoinMonsterMaui.Net.Services.Rest;
using CryptoManager.Net.Charts.Abstractions;

namespace CoinMonsterMaui.Net.Services.ChartAdapters
{
    /// <summary>
    /// Implements TradingChartPage's hard data dependency on top of <see cref="CandleCache"/>, which caches
    /// each (symbol, interval) pair's own last ~1000 candles directly (see its own doc comment for why that
    /// replaced an earlier "1m-only, derive everything else" design - fetching directly at the requested
    /// interval needs at most ~1000 candles, conveniently exactly the exchange's own per-request cap
    /// confirmed live: "Only 1000 klines can be retrieved per request" - one request covers it, no
    /// aggregation needed).
    /// </summary>
    public class AppChartDataProvider : IChartDataProvider
    {
        private const int MaxKlinesPerRequest = 1000;

        private readonly KlineService _klineService;
        private readonly CandleCache _cache;

        public AppChartDataProvider(KlineService klineService, CandleCache cache)
        {
            _klineService = klineService;
            _cache = cache;
        }

        public async Task<IReadOnlyList<ChartCandle>> GetCandlesAsync(string symbol, TimeSpan interval, DateTime start, CancellationToken ct = default)
        {
            if (!ChartIntervals.Strings.TryGetValue(interval, out var intervalString))
            {
                return [];
            }

            await EnsureCoverageAsync(symbol, interval, intervalString, start);

            // The bounded per-interval cache only ever holds the newest N candles (see CandleCache's own
            // doc comment), so a `start` older than what it currently holds - TradingChartPage's
            // CheckLoadMoreHistoryAsync asking for more history while panning left - would otherwise just
            // come back with nothing for that older range, reported live as "no more candles appear when
            // scrolling left". Fetch that missing older slice straight from the server instead. It's
            // deliberately NOT written into the cache: doing so would just have it immediately deleted again
            // by the very prune this cache exists for (it always keeps only the newest N), so there's
            // nothing to gain from persisting it - a repeat visit that far back re-fetches it again, which
            // is one cheap paged REST call, not a performance concern.
            var earliestCached = await _cache.GetEarliestOpenTimeAsync(symbol, interval);
            var older = earliestCached.HasValue && start < earliestCached.Value
                ? await FetchHistoryRangeAsync(symbol, interval, intervalString, start, earliestCached.Value)
                : [];

            var cached = await _cache.GetRangeAsync(symbol, interval, start, DateTime.UtcNow);
            return older
                .Concat(cached)
                .Select(x => new ChartCandle(x.OpenTime, x.OpenPrice, x.HighPrice, x.LowPrice, x.ClosePrice, x.Volume))
                .ToArray();
        }

        /// <summary>
        /// Backs the chart's manual refresh button: deletes the cached range so the next EnsureCoverageAsync
        /// call (from the GetCandlesAsync TradingChartPage makes right after this one) finds nothing cached
        /// there and re-fetches it from the server instead of handing back the same rows again.
        /// </summary>
        public Task RefreshAsync(string symbol, TimeSpan interval, DateTime fromInclusive) =>
            _cache.DeleteFromAsync(symbol, interval, fromInclusive);

        /// <summary>
        /// No WebSocket/auth in v1 (CryptoManagerWebSocketClient's Authenticate/Subscribe envelope implies
        /// an authenticated session, which this app deliberately has none of yet) - polls the latest 1m
        /// candle's close instead. Simple, good enough for now, swappable for a real ticker once auth exists.
        /// </summary>
        public Task<IDisposable> SubscribeLiveTickerAsync(string symbol, Action<decimal> onLastPrice)
        {
            var timer = new PeriodicTimer(TimeSpan.FromSeconds(7));
            _ = PollAsync(symbol, onLastPrice, timer);
            return Task.FromResult<IDisposable>(timer);
        }

        private async Task PollAsync(string symbol, Action<decimal> onLastPrice, PeriodicTimer timer)
        {
            // PeriodicTimer.WaitForNextTickAsync returns false once the timer is disposed, so this loop
            // exits naturally when the caller disposes the subscription - no cancellation token needed.
            while (await timer.WaitForNextTickAsync())
            {
                ApiKline[] latest = [];
                await _klineService.GetKlinesAsync(
                    klines => { latest = klines.ToArray(); return Task.CompletedTask; },
                    _ => Task.CompletedTask,
                    symbol,
                    "1m",
                    limit: 1);

                var lastClose = latest.OrderBy(x => x.OpenTime).LastOrDefault()?.ClosePrice;
                if (lastClose != null)
                {
                    onLastPrice(lastClose.Value);
                }
            }
        }

        /// <summary>
        /// Pages forward (in <see cref="MaxKlinesPerRequest"/>-sized chunks - the server's real per-request
        /// cap) from wherever this (symbol, interval)'s cache left off, until it reaches "now". For the
        /// common case (cache already has the last ~1000 candles, just needs the last few minutes/hours
        /// added) this is a single request; it only loops further when catching up after a longer gap
        /// (first view of a symbol/interval, or the app not having been opened in a while).
        /// </summary>
        private async Task EnsureCoverageAsync(string symbol, TimeSpan interval, string intervalString, DateTime start)
        {
            var latestCached = await _cache.GetLatestOpenTimeAsync(symbol, interval);
            var fetchFrom = latestCached.HasValue ? latestCached.Value.Add(interval) : start;

            const int maxIterations = 20; // 20 * 1000 candles - generous ceiling, not a real limit
            for (var i = 0; i < maxIterations && fetchFrom < DateTime.UtcNow; i++)
            {
                ApiKline[] fetched = [];
                await _klineService.GetKlinesAsync(
                    klines => { fetched = klines.ToArray(); return Task.CompletedTask; },
                    _ => Task.CompletedTask,
                    symbol,
                    intervalString,
                    startTime: fetchFrom,
                    limit: MaxKlinesPerRequest);

                if (fetched.Length == 0)
                {
                    break;
                }

                await _cache.UpsertAsync(symbol, interval, fetched);

                var newestFetched = fetched.Max(x => x.OpenTime);
                if (newestFetched <= fetchFrom)
                {
                    break; // no forward progress - avoid an infinite loop on unexpected server behavior
                }

                fetchFrom = newestFetched.Add(interval);
                if (fetched.Length < MaxKlinesPerRequest)
                {
                    break; // fewer than requested = caught up (or the exchange has no more history)
                }
            }
        }

        /// <summary>
        /// Pages forward from <paramref name="start"/> in <see cref="MaxKlinesPerRequest"/>-sized chunks,
        /// same as <see cref="EnsureCoverageAsync"/>, but stops once it reaches <paramref name="beforeExclusive"/>
        /// (the cache's own earliest candle) and returns what it fetched instead of writing it to the cache -
        /// see the caller in <see cref="GetCandlesAsync"/> for why it's kept out of the cache.
        /// </summary>
        private async Task<List<ApiKline>> FetchHistoryRangeAsync(string symbol, TimeSpan interval, string intervalString, DateTime start, DateTime beforeExclusive)
        {
            var result = new List<ApiKline>();
            var fetchFrom = start;

            const int maxIterations = 20;
            for (var i = 0; i < maxIterations && fetchFrom < beforeExclusive; i++)
            {
                ApiKline[] fetched = [];
                await _klineService.GetKlinesAsync(
                    klines => { fetched = klines.ToArray(); return Task.CompletedTask; },
                    _ => Task.CompletedTask,
                    symbol,
                    intervalString,
                    startTime: fetchFrom,
                    limit: MaxKlinesPerRequest);

                if (fetched.Length == 0)
                {
                    break;
                }

                result.AddRange(fetched.Where(x => x.OpenTime < beforeExclusive));

                var newestFetched = fetched.Max(x => x.OpenTime);
                if (newestFetched <= fetchFrom)
                {
                    break; // no forward progress - avoid an infinite loop on unexpected server behavior
                }

                if (newestFetched >= beforeExclusive || fetched.Length < MaxKlinesPerRequest)
                {
                    break; // reached the cache's own earliest candle, or the exchange has no more history
                }

                fetchFrom = newestFetched.Add(interval);
            }

            return result;
        }
    }
}
