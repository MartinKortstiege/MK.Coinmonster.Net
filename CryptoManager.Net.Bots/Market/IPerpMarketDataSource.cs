using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Market;

/// <summary>One USDT perpetual contract as the bot sees it.</summary>
/// <param name="Symbol">The exchange's own perpetual symbol ("BTCUSDT", "BTC-USDT-SWAP", ...) - what
/// <c>DcaBotConfig.Symbol</c> holds.</param>
/// <param name="Rules">Trading rules with quantities in BASE asset (contract sizes already converted).</param>
/// <param name="ListingTime">First available data, if the source knows it (most don't - the backtest data store
/// detects it from the data instead).</param>
/// <param name="Assumptions">German notes on values that are defaults rather than exchange data (unknown fees,
/// unknown maintenance margin rate, ...) - shown with backtest results.</param>
public sealed record PerpSymbolInfo(
    string Exchange,
    string Symbol,
    string BaseAsset,
    string QuoteAsset,
    SymbolTradingRules Rules,
    DateTime? ListingTime,
    IReadOnlyList<string> Assumptions);

/// <param name="Rate">Funding rate as a FRACTION (0.0001 = 0.01 %); positive = longs pay shorts.</param>
public readonly record struct FundingPoint(DateTime Time, decimal Rate);

/// <summary>Market data could not be loaded (exchange error, unsupported exchange or symbol). German message.</summary>
public sealed class MarketDataException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Public perpetual market data of any exchange (ARCHITEKTUR §7.1, decision E4) - no API key, no server. Each data
/// call returns ONE page; paging, caching and gap filling are the caller's job (CoinMonsterMaui's
/// BacktestDataStore). Implemented in CryptoManager.Net.Trading on top of CryptoClients.Net, so this library stays
/// free of exchange SDKs (decision E2).
/// </summary>
public interface IPerpMarketDataSource
{
    /// <summary>Exchanges offering USDT perpetual klines and symbols through this source.</summary>
    IReadOnlyList<string> SupportedExchanges { get; }

    /// <summary>All tradable USDT perpetuals of the exchange. Rules without exchange-specific extras (no
    /// maintenance margin rate) - use <see cref="GetSymbolAsync"/> for one symbol in full detail.</summary>
    Task<IReadOnlyList<PerpSymbolInfo>> GetSymbolsAsync(string exchange, CancellationToken ct = default);

    /// <summary>One symbol with everything the source can find out (e.g. Bybit's maintenance margin rate).</summary>
    Task<PerpSymbolInfo> GetSymbolAsync(string exchange, string symbol, CancellationToken ct = default);

    /// <summary>Max. candles per request of the exchange (differs widely: Bybit 1000, OKX 100, ...).</summary>
    int GetKlinePageSize(string exchange);

    /// <summary>Candles with open time in [<paramref name="from"/>, <paramref name="to"/>), ascending. The caller
    /// keeps the window at most (page size − 1) intervals long, so it fits one request whether the exchange treats
    /// the end time as inclusive or exclusive. Empty = the exchange has no data there.</summary>
    Task<IReadOnlyList<Candle>> GetKlinesAsync(string exchange, string symbol, TimeSpan interval, DateTime from, DateTime to, CancellationToken ct = default);

    /// <summary>Max. funding entries per request of the exchange.</summary>
    int GetFundingPageSize(string exchange);

    /// <summary>Funding settlements with time in [<paramref name="from"/>, <paramref name="to"/>), ascending; same
    /// window rule as <see cref="GetKlinesAsync"/> with one-hour steps.</summary>
    Task<IReadOnlyList<FundingPoint>> GetFundingHistoryAsync(string exchange, string symbol, DateTime from, DateTime to, CancellationToken ct = default);
}

/// <summary>Progress of a data download: "Lade Kursdaten … 12/44".</summary>
/// <param name="Stage">German stage label ("Kursdaten", "Funding", "Listing-Suche").</param>
public sealed record DataLoadProgress(string Stage, int Done, int Total);
