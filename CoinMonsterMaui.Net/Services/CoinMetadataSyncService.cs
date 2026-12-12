using CoinMonsterMaui.Net.Data;
using CryptoManager.Net.CoinGecko;

namespace CoinMonsterMaui.Net.Services
{
    /// <summary>
    /// Populates <see cref="CoinMetadataCache"/> from CoinGecko in the background - runs at most once per app
    /// session. CoinGecko's free API has no bulk "details for these symbols" endpoint, so filling in genesis
    /// date/logo for a ~100-symbol watchlist costs ~100 individually paced requests (see
    /// <see cref="CoinMetadataBatchFetcher"/>) - nowhere close to something to redo on every 15s watchlist
    /// refresh. <see cref="ChartAdapters.AppWatchlistProvider"/> triggers this fire-and-forget on its first
    /// load; later calls just no-op since a run is already in progress or done.
    /// </summary>
    public class CoinMetadataSyncService
    {
        /// <summary>How long a cached row is trusted before it's worth spending another CoinGecko request on
        /// it - this data (name, logo, genesis date) essentially never changes, so a long window is fine and
        /// keeps free-tier request volume down across app restarts.</summary>
        private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

        /// <summary>Cheap call (one request covers up to 250 coins) used to resolve a base-asset ticker
        /// symbol to its CoinGecko id - large enough to cover a top-100-by-Binance-volume watchlist almost
        /// entirely, since that list is itself dominated by large-market-cap coins.</summary>
        private const int TopCoinsPoolSize = 250;

        private readonly ICoinMetadataService _coinGecko;
        private readonly CoinMetadataCache _cache;
        private readonly SemaphoreSlim _lock = new(1, 1);
        private bool _started;

        public CoinMetadataSyncService(ICoinMetadataService coinGecko, CoinMetadataCache cache)
        {
            _coinGecko = coinGecko;
            _cache = cache;
        }

        public async Task EnsureStartedAsync(IReadOnlyCollection<string> baseAssetSymbols)
        {
            if (_started || baseAssetSymbols.Count == 0)
            {
                return;
            }

            await _lock.WaitAsync();
            try
            {
                if (_started)
                {
                    return;
                }

                _started = true;
            }
            finally
            {
                _lock.Release();
            }

            _ = RunAsync(baseAssetSymbols);
        }

        private async Task RunAsync(IReadOnlyCollection<string> baseAssetSymbols)
        {
            try
            {
                var staleOrMissing = await _cache.GetSymbolsNeedingRefreshAsync(baseAssetSymbols, MaxAge);
                if (staleOrMissing.Count == 0)
                {
                    return;
                }

                var topCoins = await _coinGecko.GetTopCoinsAsync(TopCoinsPoolSize);
                var idBySymbol = topCoins
                    .GroupBy(x => x.Symbol, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().CoinGeckoId, StringComparer.OrdinalIgnoreCase);

                var idsToFetch = staleOrMissing
                    .Where(idBySymbol.ContainsKey)
                    .Select(s => idBySymbol[s])
                    .Distinct()
                    .ToArray();

                var fetcher = new CoinMetadataBatchFetcher(_coinGecko);
                await foreach (var details in fetcher.FetchDetailsAsync(idsToFetch))
                {
                    await _cache.UpsertAsync(details);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CoinMetadataSyncService] Sync failed: {ex}");
            }
        }
    }
}
