using System.Collections.Concurrent;
using CoinMonsterMaui.Net.Data;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Market;
using CryptoManager.Net.Charts.Abstractions;

namespace CoinMonsterMaui.Net.Services.Bots
{
    /// <summary>A watchlist id resolved to the exchange's USDT perpetual - or the German reason why not.</summary>
    public sealed record PerpResolution(string WatchlistId, PerpSymbolInfo? Symbol, string? Error);

    /// <summary>
    /// TradingChartPage data for the DCA-bot page (ARCHITEKTUR §7.4): PERPETUAL candles, because the bot trades the
    /// perpetual and its preview/backtest refer to perpetual prices - the Markets page's AppChartDataProvider shows the
    /// server's spot candles. The chart keeps speaking watchlist ids ("Bybit-BTC-USDT"); they're resolved to the
    /// exchange's perpetual (<see cref="PerpSymbolResolver"/>) once per instance.
    /// </summary>
    /// <remarks>
    /// <para>Closed candles of every interval come from <see cref="BacktestDataStore"/> (EnsureRange downloads only
    /// what is missing and keeps it - the 1m candles a later backtest needs are then already there). The store holds
    /// closed candles only, so the still-open candle is fetched straight from the exchange and appended.</para>
    /// <para>Never throws into the chart: TradingChartPage has no error handling around its loads (a symbol switch
    /// would end in Blazor's unhandled-error bar). A symbol that isn't a perpetual or an exchange error yields no
    /// candles; the panel shows the reason via <see cref="ResolveAsync"/>.</para>
    /// <para>While a backtest result is shown, its candles may come from another exchange than the pair's (D2: Binance
    /// for every backtest) - <see cref="SetCandleSource"/> switches the candles of one watchlist id without switching
    /// the chart's symbol, so the panel stays on the pair it configures.</para>
    /// </remarks>
    public sealed class PerpChartDataProvider : IChartDataProvider
    {
        private static readonly TimeSpan LivePollInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);

        private readonly BacktestDataStore _store;
        private readonly IPerpMarketDataSource _source;
        private readonly ConcurrentDictionary<string, Task<PerpResolution>> _resolutions = new(StringComparer.OrdinalIgnoreCase);
        private volatile CandleSourceOverride? _candleSource;

        private sealed record CandleSourceOverride(string WatchlistId, PerpSymbolInfo Perpetual);

        public PerpChartDataProvider(BacktestDataStore store, IPerpMarketDataSource source)
        {
            _store = store;
            _source = source;
        }

        /// <summary>Candles (and live ticks) of <paramref name="watchlistId"/> from <paramref name="perpetual"/>
        /// instead of the pair's own exchange; null ends that. The chart has to reload afterwards.</summary>
        public void SetCandleSource(string watchlistId, PerpSymbolInfo? perpetual)
            => _candleSource = perpetual == null ? null : new CandleSourceOverride(watchlistId, perpetual);

        /// <summary>The perpetual whose candles the chart shows for <paramref name="watchlistId"/>.</summary>
        private async Task<PerpSymbolInfo?> CandlePerpetualAsync(string watchlistId)
            => _candleSource is { } candleSource && string.Equals(candleSource.WatchlistId, watchlistId, StringComparison.OrdinalIgnoreCase)
                ? candleSource.Perpetual
                : (await ResolveAsync(watchlistId)).Symbol;

        /// <summary>Watchlist id → perpetual incl. trading rules; cached for the lifetime of this instance (the store
        /// itself caches symbol data for 24 h).</summary>
        public Task<PerpResolution> ResolveAsync(string watchlistId)
            => _resolutions.GetOrAdd(watchlistId, ResolveCoreAsync);

        /// <summary>Close of the newest 1m candle - the reference price of the preview and the live ticker.</summary>
        public async Task<decimal?> GetLastPriceAsync(PerpSymbolInfo symbol, CancellationToken ct = default)
        {
            var now = DateTime.UtcNow;
            var from = Floor(now, OneMinute) - OneMinute - OneMinute;
            var candles = await _source.GetKlinesAsync(symbol.Exchange, symbol.Symbol, OneMinute, from, now + OneMinute, ct);
            return candles.Count > 0 ? candles[^1].Close : null;
        }

        public async Task<IReadOnlyList<ChartCandle>> GetCandlesAsync(string symbol, TimeSpan interval, DateTime start, CancellationToken ct = default)
        {
            if (await CandlePerpetualAsync(symbol) is not { } perp)
            {
                return [];
            }

            var result = new List<ChartCandle>();
            try
            {
                var now = DateTime.UtcNow;
                await _store.EnsureRangeAsync(perp.Exchange, perp.Symbol, start, now, ct: ct, interval: interval);
                var series = await _store.LoadSeriesAsync(perp.Exchange, perp.Symbol, start, now, interval, ct);
                for (var i = 0; i < series.Count; i++)
                {
                    result.Add(ToChartCandle(series[i]));
                }

                var openFrom = series.LastOpenTime is { } last ? last + interval : Floor(now, interval);
                var open = await _source.GetKlinesAsync(perp.Exchange, perp.Symbol, interval, openFrom, Floor(now, interval) + interval, ct);
                result.AddRange(open.Select(ToChartCandle));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine($"[PerpChartDataProvider] {symbol} {interval}: {ex}");
            }

            return result;
        }

        /// <summary>Polls the newest 1m close every <see cref="LivePollInterval"/> (no WebSocket in stage 1).</summary>
        public Task<IDisposable> SubscribeLiveTickerAsync(string symbol, Action<decimal> onLastPrice)
        {
            var timer = new PeriodicTimer(LivePollInterval);
            _ = PollAsync(symbol, onLastPrice, timer);
            return Task.FromResult<IDisposable>(timer);
        }

        private async Task PollAsync(string watchlistId, Action<decimal> onLastPrice, PeriodicTimer timer)
        {
            // WaitForNextTickAsync returns false once the subscription (the timer) is disposed.
            while (await timer.WaitForNextTickAsync())
            {
                try
                {
                    if (await CandlePerpetualAsync(watchlistId) is { } perp && await GetLastPriceAsync(perp) is { } price)
                    {
                        onLastPrice(price);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[PerpChartDataProvider] live poll {watchlistId}: {ex.Message}");
                }
            }
        }

        private async Task<PerpResolution> ResolveCoreAsync(string watchlistId)
        {
            try
            {
                return new PerpResolution(watchlistId, await _store.ResolveWatchlistSymbolAsync(watchlistId), null);
            }
            catch (Exception ex) when (ex is MarketDataException or FormatException)
            {
                return new PerpResolution(watchlistId, null, ex.Message);
            }
            catch (Exception ex)
            {
                // Network/exchange trouble is not a property of the symbol - don't cache it, the next call retries.
                _resolutions.TryRemove(watchlistId, out _);
                return new PerpResolution(watchlistId, null, $"Handelsregeln konnten nicht geladen werden: {ex.Message}");
            }
        }

        private static ChartCandle ToChartCandle(Candle c) => new(c.OpenTime, c.Open, c.High, c.Low, c.Close, c.Volume);

        private static DateTime Floor(DateTime value, TimeSpan interval)
            => new(value.Ticks / interval.Ticks * interval.Ticks, DateTimeKind.Utc);
    }
}
