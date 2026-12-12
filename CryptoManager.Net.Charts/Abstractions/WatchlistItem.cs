namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// One row of the watchlist panel. <see cref="Symbol"/> is the id a provider's GetCandlesAsync/
/// SubscribeLiveTickerAsync actually expect (e.g. CryptoManager.Net's composite "Binance-BTC-USDT"), while
/// <see cref="DisplayName"/> is what WatchlistPanel/ChartToolbar render to the user (e.g. "BTC/USDT",
/// without the exchange prefix) - falls back to <see cref="Symbol"/> for a provider with no cleaner name to
/// give (kept equal for CryptoSeeker's plain-ticker ids, which have no prefix to strip in the first place).
/// <see cref="Exchange"/> is optional (a provider with only one exchange, or none at all, can leave it
/// null) and drives WatchlistPanel's exchange filter. <see cref="Group"/> is optional too - a provider with
/// no real grouping concept returns null/the same value for every item, and WatchlistPanel renders
/// everything under one unlabeled section. <see cref="IconUrl"/> is optional - WatchlistPanel falls back to
/// a generic icon when a provider has none.
///
/// <see cref="CoinName"/>/<see cref="MarketCapRank"/>/<see cref="GenesisDate"/>/<see cref="Volume24h"/> back
/// SymbolInfoPanel (the resizable panel below the watchlist list) - all optional, all null for a provider
/// with no such metadata (e.g. CryptoSeeker's SeekerWatchlistProvider), in which case SymbolInfoPanel just
/// omits that row instead of showing an empty one.
/// </summary>
public record WatchlistItem(
    string Symbol,
    string DisplayName,
    string? Exchange,
    string? Group,
    string? IconUrl,
    decimal LastPrice,
    decimal ChangeAbs,
    decimal ChangePercent,
    string? CoinName = null,
    int? MarketCapRank = null,
    DateTime? GenesisDate = null,
    decimal? Volume24h = null);
