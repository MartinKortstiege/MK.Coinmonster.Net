namespace CryptoManager.Net.CoinGecko;

/// <summary>
/// Coin metadata as pulled from CoinGecko - the "who is this coin" info CryptoSeeker.Net used to attach to
/// its own WatchListEntry (name, logo, genesis date, market-cap rank), trimmed to just the CoinGecko-derived
/// fields so this stays reusable by any host (CoinMonsterMaui.Net today, CryptoManager.Net's server later)
/// without depending on either one's own domain model (bot config, exchange enums, etc.).
/// </summary>
public class CoinMetadata
{
    /// <summary>CoinGecko's own id for this coin (e.g. "bitcoin") - the key every other CoinGecko endpoint
    /// (asset details, market chart, ...) is looked up by.</summary>
    public required string CoinGeckoId { get; init; }

    /// <summary>Ticker symbol, lowercase as CoinGecko returns it (e.g. "btc") - not necessarily the same
    /// casing/format as an exchange's own trading-pair symbol.</summary>
    public required string Symbol { get; init; }

    public required string Name { get; init; }

    /// <summary>Market-cap rank at the time this was fetched (1 = largest by market cap), or null if
    /// CoinGecko didn't report one (e.g. very low-cap or delisted coins).</summary>
    public int? MarketCapRank { get; init; }

    /// <summary>UTC date the coin's genesis block was mined, or null if CoinGecko has none on file (common
    /// for non-blockchain-native assets, e.g. wrapped tokens or stablecoins).</summary>
    public DateTime? GenesisDate { get; init; }

    public CoinImageUrls? Image { get; init; }

    /// <summary>When this record was fetched from CoinGecko (UTC) - callers use this to decide when a cached
    /// copy is stale enough to warrant a refresh; CoinGecko's free tier rate limit makes refreshing on every
    /// read impossible.</summary>
    public DateTime FetchedAtUtc { get; init; } = DateTime.UtcNow;
}

public class CoinImageUrls
{
    public string? Thumb { get; init; }
    public string? Small { get; init; }
    public string? Large { get; init; }
}
