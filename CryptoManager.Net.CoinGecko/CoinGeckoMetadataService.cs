using CoinGecko.Net.Clients;

namespace CryptoManager.Net.CoinGecko;

/// <summary>
/// <see cref="ICoinMetadataService"/> backed by the CoinGecko.Net NuGet package, talking straight to
/// CoinGecko's public REST API - no dependency on CryptoManager.Net's own server, so a host (CoinMonsterMaui.
/// Net) can fetch this without it running. Uses the same package/client CryptoSeeker.Net's own
/// MarketDataClientCoinGecko already relied on for the same purpose, just wrapped behind a plain,
/// host-agnostic interface instead of that project's own domain model.
/// </summary>
public class CoinGeckoMetadataService : ICoinMetadataService, IDisposable
{
    private readonly CoinGeckoRestClient _client;
    private readonly bool _ownsClient;

    /// <param name="client">Optionally inject an existing client (e.g. one already configured with an API
    /// key for CoinGecko's paid tier via CoinGeckoRestOptions) - when omitted, a plain client against the
    /// free public API is created and owned/disposed by this instance.</param>
    public CoinGeckoMetadataService(CoinGeckoRestClient? client = null)
    {
        _client = client ?? new CoinGeckoRestClient();
        _ownsClient = client == null;
    }

    public async Task<IReadOnlyList<CoinMetadata>> GetTopCoinsAsync(int count, string vsCurrency = "usd", CancellationToken cancellationToken = default)
    {
        var result = new List<CoinMetadata>();
        const int maxPageSize = 250; // CoinGecko's own per-page cap for this endpoint.
        var page = 1;

        while (result.Count < count)
        {
            var take = Math.Min(maxPageSize, count - result.Count);
            var response = await _client.Api.GetMarketsAsync(
                quoteAsset: vsCurrency, order: "market_cap_desc", page: page, pageSize: take, ct: cancellationToken).ConfigureAwait(false);

            if (!response.Success || response.Data == null)
            {
                break;
            }

            var pageItems = response.Data.ToArray();
            if (pageItems.Length == 0)
            {
                break;
            }

            foreach (var item in pageItems)
            {
                result.Add(new CoinMetadata
                {
                    CoinGeckoId = item.Id,
                    Symbol = item.Symbol,
                    Name = item.Name,
                    MarketCapRank = (int?)item.MarketCapRank,
                });
            }

            if (pageItems.Length < take)
            {
                break; // Short page - CoinGecko has nothing further, no point requesting another.
            }

            page++;
        }

        return result;
    }

    public async Task<CoinMetadata?> GetCoinDetailsAsync(string coinGeckoId, CancellationToken cancellationToken = default)
    {
        // Everything but the image/genesis-date/rank fields this service actually exposes is switched off -
        // market/community/developer data and tickers make this response dramatically larger for no benefit
        // here, and localization is a large multi-language name dictionary this never reads either.
        var response = await _client.Api.GetAssetDetailsAsync(
            coinGeckoId,
            localization: false,
            tickers: false,
            marketData: false,
            communityData: false,
            developerData: false,
            sparkline: false,
            ct: cancellationToken).ConfigureAwait(false);

        if (!response.Success || response.Data == null)
        {
            return null;
        }

        var data = response.Data;
        return new CoinMetadata
        {
            CoinGeckoId = data.Id,
            Symbol = data.Symbol,
            Name = data.Name,
            MarketCapRank = data.MarketCapRank,
            GenesisDate = data.GenesisDate,
            Image = data.Image == null
                ? null
                : new CoinImageUrls { Thumb = data.Image.Thumb, Small = data.Image.Small, Large = data.Image.Large },
        };
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }
}
