using CryptoManager.Net.Charts.Abstractions;
using Mko.CryptoSeeker.Contracts;

namespace Mko.CryptoSeeker.Controls.Ticker.Services.ChartAdapters
{
    /// <summary>
    /// Wraps IWatchListService.LoadWatchlistAsync() (same source ChartV2/V3/V4 use) for the symbol list, and
    /// ISymbolDataService for today's change: fetches each symbol's 1-day candle starting at today's UTC
    /// midnight (same local-cache-backed pipeline as the chart itself) and uses its OpenPrice as "today's
    /// open" and ClosePrice as an initial last-price estimate - TradingChartPage immediately overwrites that
    /// estimate (and keeps Change/Change% in sync) via real ticker updates once
    /// IChartDataProvider.SubscribeLiveTickerAsync kicks in for every watchlist row. WatchListEntry has no
    /// Group/category field today, so every item lands in one unlabeled group.
    /// </summary>
    public class SeekerWatchlistProvider : IWatchlistProvider
    {
        private readonly IWatchListService _watchList;
        private readonly ISymbolDataService _symbolData;

        public SeekerWatchlistProvider(IWatchListService watchList, ISymbolDataService symbolData)
        {
            _watchList = watchList;
            _symbolData = symbolData;
        }

        public async Task<IReadOnlyList<WatchlistItem>> GetWatchlistAsync()
        {
            var entries = (await _watchList.LoadWatchlistAsync())
                .Where(x => !x.Symbol.Contains("CURRENYPRICEIN"))
                .OrderByDescending(x => x.CheckValue)
                .ToArray();

            var todayStart = DateTime.UtcNow.Date;
            var items = await Task.WhenAll(entries.Select(async entry =>
            {
                decimal lastPrice = 0;
                decimal changeAbs = 0;
                decimal changePercent = 0;
                try
                {
                    var todayCandles = await _symbolData.GetSymbolPriceAsync(entry.Symbol, TimeSpan.FromDays(1), todayStart);
                    var today = todayCandles.OrderBy(c => c.OpenTime).LastOrDefault();
                    if (today?.OpenPrice is > 0 && today.ClosePrice != null)
                    {
                        lastPrice = today.ClosePrice.Value;
                        changeAbs = lastPrice - today.OpenPrice.Value;
                        changePercent = changeAbs / today.OpenPrice.Value * 100;
                    }
                }
                catch
                {
                    // Best-effort: one symbol's price pipeline failing (delisted, unsupported exchange, ...)
                    // shouldn't block the rest of the watchlist from loading.
                }

                // CryptoSeeker's symbols are plain tickers ("BTCUSDT") with no exchange prefix to strip, so
                // DisplayName is just the symbol itself.
                return new WatchlistItem(entry.Symbol, entry.Symbol, entry.Exchange.ToString(), null, entry.Image?.Small, lastPrice, changeAbs, changePercent);
            }));

            return items;
        }
    }
}
