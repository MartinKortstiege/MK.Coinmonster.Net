using CryptoManager.Net.Charts.Abstractions;
using CryptoManager.Net.UI.Services.Rest;

namespace CryptoManager.Net.UI.Services.ChartAdapters
{
    /// <summary>
    /// CryptoManager.Net.UI has no user-curated watchlist/favorites concept yet (see the shared feature
    /// plan) - this just surfaces the generic symbol list (sorted by volume) as one unlabeled group.
    /// <see cref="WatchlistItem.Symbol"/> carries ApiSymbol.Id (not a display name), because that's what
    /// KlinesController/the ticker stream key off - see UiChartDataProvider. DisplayName uses ApiSymbol.Name
    /// (already the clean "BTC/USDT" form, no exchange prefix).
    /// </summary>
    public class UiWatchlistProvider : IWatchlistProvider
    {
        private readonly SymbolService _symbolService;

        public UiWatchlistProvider(SymbolService symbolService)
        {
            _symbolService = symbolService;
        }

        public async Task<IReadOnlyList<WatchlistItem>> GetWatchlistAsync()
        {
            IReadOnlyList<WatchlistItem> items = [];
            await _symbolService.GetSymbolsAsync(
                page =>
                {
                    items = page.Items
                        .Select(x =>
                        {
                            var lastPrice = x.LastPrice ?? 0;
                            var changePercent = x.ChangePercentage ?? 0;
                            var changeAbs = lastPrice * changePercent / 100;
                            return new WatchlistItem(x.Id, x.Name, x.Exchange, null, null, lastPrice, changeAbs, changePercent);
                        })
                        .ToArray();
                    return Task.CompletedTask;
                },
                null,
                sort: "UsdVolume",
                pageSize: 100);

            return items;
        }
    }
}
