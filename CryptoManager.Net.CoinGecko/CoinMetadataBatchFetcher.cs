using System.Runtime.CompilerServices;

namespace CryptoManager.Net.CoinGecko;

/// <summary>
/// Paces <see cref="ICoinMetadataService.GetCoinDetailsAsync"/> calls across many coins - CoinGecko's free
/// tier has no bulk "details for N ids" endpoint (only <see cref="ICoinMetadataService.GetTopCoinsAsync"/> is
/// cheap/batched) and rate-limits aggressively, so fetching details for e.g. a top-100 watchlist means one
/// request per coin, spread out over time. CryptoSeeker.Net's own MarketDataClientCoinGecko had this same
/// pacing/retry logic hand-rolled inline; centralized here instead so both CoinMonsterMaui.Net today and
/// CryptoManager.Net's server later share one implementation.
/// </summary>
public class CoinMetadataBatchFetcher
{
    private readonly ICoinMetadataService _service;
    private readonly TimeSpan _delayBetweenCalls;
    private readonly TimeSpan _retryDelay;

    /// <param name="delayBetweenCalls">Pause after every successfully fetched coin, successful or not -
    /// defaults to 2s (roughly CoinGecko's free-tier ballpark of ~30 calls/minute). Tune down if a paid tier
    /// API key is configured on the underlying client, up if 429s are still observed.</param>
    /// <param name="retryDelay">Extra pause before the single retry attempt after a failed/empty fetch -
    /// defaults to 30s, long enough to ride out a transient rate-limit block.</param>
    public CoinMetadataBatchFetcher(ICoinMetadataService service, TimeSpan? delayBetweenCalls = null, TimeSpan? retryDelay = null)
    {
        _service = service;
        _delayBetweenCalls = delayBetweenCalls ?? TimeSpan.FromSeconds(2);
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(30);
    }

    /// <summary>
    /// Fetches details for each id in turn, spaced out to stay under the rate limit, retrying once (after
    /// <see cref="_retryDelay"/>) on a failed/empty result before giving up on that one id and moving on to
    /// the next. Yields each result as soon as it's fetched rather than buffering the whole batch, so a
    /// caller can persist incrementally (see CoinMonsterMaui.Net's CoinMetadataCache) instead of losing
    /// everything already fetched if cancelled partway through a long-running batch.
    /// </summary>
    public async IAsyncEnumerable<CoinMetadata> FetchDetailsAsync(
        IEnumerable<string> coinGeckoIds, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var id in coinGeckoIds)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                yield break;
            }

            var details = await FetchOneWithRetryAsync(id, cancellationToken).ConfigureAwait(false);
            if (details != null)
            {
                yield return details;
            }

            await Task.Delay(_delayBetweenCalls, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<CoinMetadata?> FetchOneWithRetryAsync(string coinGeckoId, CancellationToken cancellationToken)
    {
        var first = await TryFetchAsync(coinGeckoId, cancellationToken).ConfigureAwait(false);
        if (first != null)
        {
            return first;
        }

        await Task.Delay(_retryDelay, cancellationToken).ConfigureAwait(false);
        return await TryFetchAsync(coinGeckoId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CoinMetadata?> TryFetchAsync(string coinGeckoId, CancellationToken cancellationToken)
    {
        try
        {
            return await _service.GetCoinDetailsAsync(coinGeckoId, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }
}
