using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Market;

public enum ArchiveFileKind
{
    Month,
    Day
}

/// <summary>Which candles of the archive: the traded (last) price, or the mark price exchanges liquidate on (D3).</summary>
public enum ArchivePrice
{
    Last,
    Mark
}

/// <summary>The period one archive file covers: a whole UTC month or a whole UTC day.</summary>
public readonly record struct ArchiveFile(ArchiveFileKind Kind, DateTime Start)
{
    public DateTime End => Kind == ArchiveFileKind.Month ? Start.AddMonths(1) : Start.AddDays(1);

    public TimeRange Range => new(Start, End);

    public static ArchiveFile Month(DateTime time) => new(ArchiveFileKind.Month, new DateTime(time.Year, time.Month, 1, 0, 0, 0, DateTimeKind.Utc));

    public static ArchiveFile Day(DateTime time) => new(ArchiveFileKind.Day, new DateTime(time.Year, time.Month, time.Day, 0, 0, 0, DateTimeKind.Utc));
}

/// <summary>
/// Published bulk files of an exchange's perpetual market data (decided 2026-10-26: backtest candles come ONLY from
/// Binance's zip files on data.binance.vision, ARCHITEKTUR §12.1a). One file is one UTC month or day of 1m candles;
/// funding is published per month only. Implemented in CryptoManager.Net.Trading - this library stays free of I/O
/// (decision E2); <see cref="ArchivePlanner"/> decides which files to fetch.
/// </summary>
public interface IPerpArchiveSource
{
    /// <summary>Exchanges whose archive this source reads ("Binance").</summary>
    IReadOnlyList<string> SupportedExchanges { get; }

    /// <summary>First month the exchange's archive can have files for (its perpetual market's launch) - the lower end
    /// of the search for a symbol's first file.</summary>
    DateTime GetArchiveStart(string exchange);

    /// <summary>Whether the 1m candle file exists (a cheap HEAD request).</summary>
    Task<bool> ExistsAsync(string exchange, string symbol, ArchiveFile file, ArchivePrice price = ArchivePrice.Last, CancellationToken ct = default);

    /// <summary>The 1m candles of one file, ascending; null when the file is not (yet) published. Mark price
    /// candles have no volume (0).</summary>
    /// <exception cref="MarketDataException">The file is damaged (checksum) or the archive is unreachable.</exception>
    Task<IReadOnlyList<Candle>?> GetCandlesAsync(string exchange, string symbol, ArchiveFile file, ArchivePrice price = ArchivePrice.Last,
        CancellationToken ct = default);

    /// <summary>Funding settlements of one UTC month, ascending; null when the month's file is not (yet) published.</summary>
    Task<IReadOnlyList<FundingPoint>?> GetFundingAsync(string exchange, string symbol, DateTime month, CancellationToken ct = default);
}
