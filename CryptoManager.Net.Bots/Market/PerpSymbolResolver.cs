namespace CryptoManager.Net.Bots.Market;

/// <summary>
/// Maps a watchlist id ("Bybit-BTC-USDT" - the app's spot-based composite id) to the exchange's USDT perpetual by
/// base and quote asset (ARCHITEKTUR §7.1). Prefixed contracts such as 1000PEPEUSDT are deliberately NOT guessed in
/// v1 - no exact base/quote match means "not available as perpetual".
/// </summary>
public static class PerpSymbolResolver
{
    /// <exception cref="FormatException">Not of the form "EXCHANGE-BASE-QUOTE".</exception>
    public static (string Exchange, string BaseAsset, string QuoteAsset) ParseWatchlistId(string watchlistId)
    {
        var parts = watchlistId.Split('-');
        if (parts.Length != 3 || parts.Any(string.IsNullOrWhiteSpace))
        {
            throw new FormatException($"'{watchlistId}' ist keine gültige Symbol-Id (erwartet: BÖRSE-BASIS-QUOTE).");
        }

        return (parts[0], parts[1], parts[2]);
    }

    public static PerpSymbolInfo? Find(IReadOnlyList<PerpSymbolInfo> symbols, string baseAsset, string quoteAsset)
        => symbols
            .Where(s => string.Equals(s.BaseAsset, baseAsset, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(s.QuoteAsset, quoteAsset, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.Symbol, StringComparer.Ordinal)
            .FirstOrDefault();

    /// <param name="symbols">The perpetual symbols of the watchlist id's exchange.</param>
    /// <exception cref="MarketDataException">No perpetual with that base/quote on the exchange.</exception>
    public static PerpSymbolInfo Resolve(string watchlistId, IReadOnlyList<PerpSymbolInfo> symbols)
    {
        var (exchange, baseAsset, quoteAsset) = ParseWatchlistId(watchlistId);
        return Find(symbols, baseAsset, quoteAsset)
               ?? throw new MarketDataException($"{baseAsset}/{quoteAsset} ist auf {exchange} nicht als Perpetual verfügbar.");
    }
}
