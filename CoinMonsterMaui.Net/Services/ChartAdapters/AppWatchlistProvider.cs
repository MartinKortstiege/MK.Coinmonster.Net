using CoinMonsterMaui.Net.Data;
using CoinMonsterMaui.Net.Models;
using CoinMonsterMaui.Net.Services.Rest;
using CryptoManager.Net.Charts.Abstractions;
using CryptoManager.Net.CoinGecko;

namespace CoinMonsterMaui.Net.Services.ChartAdapters
{
    /// <summary>
    /// v1's watchlist shows the top <see cref="Top"/> USDT pairs BY COINGECKO MARKET-CAP RANK, scoped to
    /// whichever exchange the app is actually connected to right now (see <see cref="EffectiveExchange"/>),
    /// so a Standalone user trading on Bybit sees Bybit's coins, not a hardcoded Binance list they can't act
    /// on. WatchlistPanel's own text filter still narrows this down client-side (its exchange dropdown
    /// becomes a no-op single-entry list, harmless). DisplayName is derived from the server's own
    /// ApiSymbol.Name (the clean "BTC/USDT" form without the composite id's exchange prefix
    /// "Binance-BTC-USDT"), with the "/" stripped to match the watchlist's TradingView/Binance-style
    /// "BTCUSDT" convention.
    ///
    /// <b>Why "top by rank" instead of "top by the exchange's own reported volume":</b> confirmed live on
    /// Bitget - its tokenized US-stock products (symbols like "RIVV"/"RJPM"/"RUNH", one per underlying real
    /// stock: IVV/JPM/UNH/...) report USD volume figures in the BILLIONS, dwarfing genuine crypto pairs
    /// (BTC's own Bitget volume is ~$116M) by more than an order of magnitude. A naive "fetch the top 100 by
    /// UsdVolume" selection (this class's original approach) got entirely crowded out by these - not even
    /// ETH or SOL made it into the top 200 by volume, let alone BTC's usual #1 spot. Sorting the SAME
    /// (already wrong) selection by rank afterwards can't fix a selection that never included the real coins
    /// to begin with. The fix here selects differently: fetch CoinGecko's own top-ranked coin list first (the
    /// definition of "real, well-known cryptocurrency" this app wants), then fetch EVERY USDT pair the
    /// exchange lists and keep only the ones matching a CoinGecko-recognized symbol - Bitget's stock tokens
    /// have no CoinGecko entry at all, so they're excluded regardless of how much fake volume they report,
    /// on any exchange with this kind of data-quality quirk, not just Bitget specifically.
    /// </summary>
    public class AppWatchlistProvider : IWatchlistProvider
    {
        /// <summary>Used only before any exchange is actually configured (fresh install, Standalone not yet
        /// connected, ServerAccount not yet logged in/no key picked) - once connected, <see
        /// cref="EffectiveExchange"/> switches to the real one instead.</summary>
        public const string DefaultExchange = "Binance";
        public const string DefaultQuoteAsset = "USDT";
        public const int Top = 100;

        /// <summary>How many of CoinGecko's own top-ranked coins to consider as "real cryptocurrencies" -
        /// generously larger than <see cref="Top"/> so that even after some don't have a USDT pair on the
        /// current exchange, at least Top of them typically still do.</summary>
        private const int RankedPoolSize = 300;

        /// <summary>Every USDT pair the exchange lists needs to be in the candidate pool (see class doc
        /// comment - the exchange's own volume ordering can't be trusted to surface real coins first), not
        /// just its own top-N-by-volume - generous cap comfortably above any exchange this app currently
        /// targets (Bitget alone already lists ~1740 USDT pairs).</summary>
        private const int MaxSymbolsPerExchange = 5000;

        /// <summary>CoinGecko's top-coins call is cheap (one request) but still real network I/O against a
        /// free-tier-rate-limited API - re-fetching it on every ~15s watchlist poll (see
        /// TradingChartPage.PollWatchlistRefreshAsync) would be wasteful given market-cap RANK barely moves
        /// within minutes. Shared by all instances (the provider is transient, one per page): a fresh call per page
        /// switch ran into CoinGecko's rate limit while CoinMetadataSyncService was busy and blanked the watchlist.</summary>
        private static readonly TimeSpan RankCacheDuration = TimeSpan.FromMinutes(5);

        private static readonly SemaphoreSlim RankLock = new(1, 1);
        private static IReadOnlyDictionary<string, CoinMetadata>? _rankedCoinsBySymbol;
        private static DateTime _rankedCoinsFetchedAtUtc;

        private readonly SymbolService _symbolService;
        private readonly CoinMetadataCache _metadataCache;
        private readonly CoinMetadataSyncService _metadataSync;
        private readonly ICoinMetadataService _coinGecko;
        private readonly AppConfiguration _appConfig;

        public AppWatchlistProvider(SymbolService symbolService, CoinMetadataCache metadataCache, CoinMetadataSyncService metadataSync, ICoinMetadataService coinGecko, AppConfiguration appConfig)
        {
            _symbolService = symbolService;
            _metadataCache = metadataCache;
            _metadataSync = metadataSync;
            _coinGecko = coinGecko;
            _appConfig = appConfig;
        }

        /// <summary>The exchange whose coins the watchlist/toolbar symbol search should show - the one the
        /// app can actually trade through right now (see AppConfiguration.ConnectionMode/StandaloneExchange/
        /// ServerApiKeyExchange), falling back to <see cref="DefaultExchange"/> before any connection is
        /// configured so the app still shows something on a fresh install.</summary>
        public string EffectiveExchange => _appConfig.ConnectionMode switch
        {
            ConnectionMode.Standalone when _appConfig.StandaloneApiKeyConfigured && !string.IsNullOrEmpty(_appConfig.StandaloneExchange) => _appConfig.StandaloneExchange,
            ConnectionMode.ServerAccount when !string.IsNullOrEmpty(_appConfig.ServerApiKeyExchange) => _appConfig.ServerApiKeyExchange,
            _ => DefaultExchange
        };

        public async Task<IReadOnlyList<WatchlistItem>> GetWatchlistAsync()
        {
            var rankedCoins = await GetRankedCoinsAsync();

            ApiSymbol[] symbols = [];
            await _symbolService.GetSymbolsAsync(
                page =>
                {
                    symbols = page.Items.ToArray();
                    return Task.CompletedTask;
                },
                _ => Task.CompletedTask,
                pageSize: MaxSymbolsPerExchange,
                quoteAsset: DefaultQuoteAsset,
                exchange: EffectiveExchange);

            // See class doc comment: keep only symbols CoinGecko actually recognizes as a real
            // cryptocurrency - this is what excludes Bitget's tokenized-stock products (and any other
            // exchange's equivalent data-quality quirk) regardless of their reported volume.
            var recognized = symbols.Where(x => rankedCoins.ContainsKey(x.BaseAsset)).ToArray();

            // Fire-and-forget: fills in CoinMetadataCache from CoinGecko's per-coin detail endpoint
            // (genesis date/logo - NOT available from the bulk top-coins call above) for whatever's still
            // missing/stale, so icons for previously-unseen coins appear once the periodic watchlist refresh
            // next reloads - never awaited here, since CoinGecko's free tier means this can take minutes for
            // a fresh cache (see CoinMetadataSyncService), far too slow to hold up the watchlist itself.
            _ = _metadataSync.EnsureStartedAsync(recognized.Select(x => x.BaseAsset).Distinct().ToArray());

            var metadataByBaseAsset = await _metadataCache.GetManyAsync(recognized.Select(x => x.BaseAsset));

            var items = recognized
                .Select(x =>
                {
                    var lastPrice = x.LastPrice ?? 0;
                    var changePercent = x.ChangePercentage ?? 0;
                    var changeAbs = lastPrice * changePercent / 100;
                    // TradingView/Binance-style watchlist rows show "BTCUSDT", not the server's own
                    // "BTC/USDT" ApiSymbol.Name form - explicitly asked to drop the separator here.
                    var displayName = x.Name.Replace("/", "");
                    metadataByBaseAsset.TryGetValue(x.BaseAsset, out var detail);
                    rankedCoins.TryGetValue(x.BaseAsset, out var ranked);
                    var volume24h = x.UsdVolume ?? x.QuoteVolume ?? x.Volume;
                    // Rank/name always come from the fresh top-coins call (guaranteed present for anything
                    // that passed the ContainsKey filter above); logo/genesis date come from the slower
                    // per-coin cache once EnsureStartedAsync has had a chance to populate them.
                    return new WatchlistItem(x.Id, displayName, x.Exchange, null, detail?.Image?.Thumb, lastPrice, changeAbs, changePercent,
                        ranked?.Name ?? detail?.Name, ranked?.MarketCapRank, detail?.GenesisDate, volume24h);
                });

            return items
                .OrderBy(x => x.MarketCapRank ?? int.MaxValue)
                .ThenByDescending(x => x.Volume24h ?? 0)
                .Take(Top)
                .ToArray();
        }

        private async Task<IReadOnlyDictionary<string, CoinMetadata>> GetRankedCoinsAsync()
        {
            if (_rankedCoinsBySymbol != null && DateTime.UtcNow - _rankedCoinsFetchedAtUtc < RankCacheDuration)
            {
                return _rankedCoinsBySymbol;
            }

            await RankLock.WaitAsync();
            try
            {
                // Another page may have refreshed it while this one waited.
                if (_rankedCoinsBySymbol != null && DateTime.UtcNow - _rankedCoinsFetchedAtUtc < RankCacheDuration)
                {
                    return _rankedCoinsBySymbol;
                }

                var topCoins = await _coinGecko.GetTopCoinsAsync(RankedPoolSize);
                _rankedCoinsBySymbol = topCoins
                    .GroupBy(x => x.Symbol, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                _rankedCoinsFetchedAtUtc = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                // Best-effort - a transient CoinGecko failure (rate limit, network) shouldn't blank the
                // watchlist entirely. Keep serving the previous ranked set (even if a little stale) rather
                // than nothing; only truly nothing on the very first call, before any set has ever loaded.
                System.Diagnostics.Debug.WriteLine($"[AppWatchlistProvider] GetTopCoinsAsync failed: {ex}");
                _rankedCoinsBySymbol ??= new Dictionary<string, CoinMetadata>(StringComparer.OrdinalIgnoreCase);
            }
            finally
            {
                RankLock.Release();
            }

            return _rankedCoinsBySymbol;
        }
    }
}
