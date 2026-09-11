using CoinMonsterMaui.Net.Data;
using CoinMonsterMaui.Net.Models;
using CoinMonsterMaui.Net.Services.Rest;
using CryptoManager.Net.Charts.Abstractions;

namespace CoinMonsterMaui.Net.Services.ChartAdapters
{
    /// <summary>
    /// v1's watchlist is scoped to Binance/USDT top-100-by-volume (the concrete ask: "top 100 coins with
    /// base USDT", "Börse default Binance") rather than a browsable list across all exchanges/quote assets -
    /// simpler and matches the app's single default exchange for now. WatchlistPanel's own text filter still
    /// narrows this down client-side (its exchange dropdown becomes a no-op single-entry list, harmless).
    /// DisplayName is derived from the server's own ApiSymbol.Name (the clean "BTC/USDT" form without the
    /// composite id's exchange prefix "Binance-BTC-USDT"), with the "/" stripped to match the watchlist's
    /// TradingView/Binance-style "BTCUSDT" convention.
    /// </summary>
    public class AppWatchlistProvider : IWatchlistProvider
    {
        public const string DefaultExchange = "Binance";
        public const string DefaultQuoteAsset = "USDT";
        public const int Top = 100;

        private readonly SymbolService _symbolService;
        private readonly CoinMetadataCache _metadataCache;
        private readonly CoinMetadataSyncService _metadataSync;

        public AppWatchlistProvider(SymbolService symbolService, CoinMetadataCache metadataCache, CoinMetadataSyncService metadataSync)
        {
            _symbolService = symbolService;
            _metadataCache = metadataCache;
            _metadataSync = metadataSync;
        }

        public async Task<IReadOnlyList<WatchlistItem>> GetWatchlistAsync()
        {
            ApiSymbol[] symbols = [];
            await _symbolService.GetSymbolsAsync(
                page =>
                {
                    symbols = page.Items.ToArray();
                    return Task.CompletedTask;
                },
                _ => Task.CompletedTask,
                sort: "UsdVolume",
                pageSize: Top,
                quoteAsset: DefaultQuoteAsset,
                exchange: DefaultExchange);

            // Fire-and-forget: fills in CoinMetadataCache from CoinGecko for whatever's still missing/stale,
            // so icons for previously-unseen coins appear once the periodic watchlist refresh next reloads -
            // never awaited here, since CoinGecko's free tier means this can take minutes for a fresh cache
            // (see CoinMetadataSyncService), far too slow to hold up the watchlist itself.
            _ = _metadataSync.EnsureStartedAsync(symbols.Select(x => x.BaseAsset).Distinct().ToArray());

            var metadataByBaseAsset = await _metadataCache.GetManyAsync(symbols.Select(x => x.BaseAsset));

            return symbols
                .Select(x =>
                {
                    var lastPrice = x.LastPrice ?? 0;
                    var changePercent = x.ChangePercentage ?? 0;
                    var changeAbs = lastPrice * changePercent / 100;
                    // TradingView/Binance-style watchlist rows show "BTCUSDT", not the server's own
                    // "BTC/USDT" ApiSymbol.Name form - explicitly asked to drop the separator here.
                    var displayName = x.Name.Replace("/", "");
                    metadataByBaseAsset.TryGetValue(x.BaseAsset, out var metadata);
                    var volume24h = x.UsdVolume ?? x.QuoteVolume ?? x.Volume;
                    return new WatchlistItem(x.Id, displayName, x.Exchange, null, metadata?.Image?.Thumb, lastPrice, changeAbs, changePercent,
                        metadata?.Name, metadata?.MarketCapRank, metadata?.GenesisDate, volume24h);
                })
                .ToArray();
        }
    }
}
