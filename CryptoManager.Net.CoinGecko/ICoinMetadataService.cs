namespace CryptoManager.Net.CoinGecko;

/// <summary>
/// Host-agnostic facade over CoinGecko's public REST API for coin metadata - deliberately just the two calls
/// a watchlist actually needs (top-N ranking, per-coin details), not a full CoinGecko client wrapper. Any
/// host (CoinMonsterMaui.Net today, CryptoManager.Net's server later, per the explicit "will reuse this"
/// request) depends on this interface, not on <see cref="CoinGeckoMetadataService"/> or CoinGecko.Net
/// directly, so swapping the implementation later (a different provider, a mock for tests) doesn't ripple out.
/// </summary>
public interface ICoinMetadataService
{
    /// <summary>
    /// The top <paramref name="count"/> coins by market cap, cheapest possible CoinGecko call (one page = up
    /// to 250 coins per request) - gives rank/symbol/name/id but NOT genesis date or logo URLs (see
    /// <see cref="GetCoinDetailsAsync"/> for those, which costs one request PER coin).
    /// </summary>
    Task<IReadOnlyList<CoinMetadata>> GetTopCoinsAsync(int count, string vsCurrency = "usd", CancellationToken cancellationToken = default);

    /// <summary>
    /// Full details (genesis date, logo URLs) for one coin - costs one CoinGecko request, so callers own
    /// pacing themselves between calls when fetching details for many coins (CoinGecko's free tier rate-limits
    /// aggressively; there's no bulk "details for N ids" endpoint).
    /// </summary>
    Task<CoinMetadata?> GetCoinDetailsAsync(string coinGeckoId, CancellationToken cancellationToken = default);
}
