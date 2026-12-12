using System.Globalization;
using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Market;

/// <summary>
/// File names and CSV layout of Binance's public USDⓈ-M futures archive (https://data.binance.vision, checked
/// 2026-10-25/26). Pure text handling, kept here so it is testable without HTTP; CryptoManager.Net.Trading's
/// BinanceArchiveSource does the downloading.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>One zip per file with one CSV inside, plus a <c>.CHECKSUM</c> file ("&lt;sha256&gt;  &lt;file name&gt;").</item>
/// <item>Klines: open_time, open, high, low, close, volume, close_time, … - open_time in ms UTC. Newer files start
/// with a header line, older ones (2020) don't. Binance switched its SPOT archive to microseconds in 2025, so a time
/// above 10^14 is read as µs to be safe.</item>
/// <item>Funding: calc_time, funding_interval_hours, last_funding_rate - monthly files only (no daily ones);
/// calc_time lies a few ms after the settlement (e.g. …00005) and is cut to whole seconds.</item>
/// <item>The bucket listing (s3-ap-northeast-1…/data.binance.vision?prefix=…) is stale (ends 2025-01), the files
/// themselves are current - names are built, never listed.</item>
/// </list>
/// </remarks>
public static class BinanceArchiveFormat
{
    /// <summary>Binance launched USDⓈ-M perpetuals in September 2019; no archive file is older.</summary>
    public static readonly DateTime ArchiveStart = new(2019, 9, 1, 0, 0, 0, DateTimeKind.Utc);

    private const long MicrosecondThreshold = 100_000_000_000_000;

    /// <summary>Path of a candle file relative to https://data.binance.vision/ - "klines" for the last price,
    /// "markPriceKlines" for the mark price (same layout, volume columns 0); 1m, or 1h for an anchored VWAP's history.</summary>
    public static string KlinePath(string symbol, ArchiveFile file, ArchivePrice price = ArchivePrice.Last, ArchiveInterval interval = ArchiveInterval.OneMinute)
    {
        var folder = price == ArchivePrice.Mark ? "markPriceKlines" : "klines";
        var tf = interval.Label();
        return file.Kind == ArchiveFileKind.Month
            ? string.Create(CultureInfo.InvariantCulture, $"data/futures/um/monthly/{folder}/{symbol}/{tf}/{symbol}-{tf}-{file.Start:yyyy-MM}.zip")
            : string.Create(CultureInfo.InvariantCulture, $"data/futures/um/daily/{folder}/{symbol}/{tf}/{symbol}-{tf}-{file.Start:yyyy-MM-dd}.zip");
    }

    /// <summary>Path of a month's funding file relative to https://data.binance.vision/.</summary>
    public static string FundingPath(string symbol, DateTime month)
        => string.Create(CultureInfo.InvariantCulture, $"data/futures/um/monthly/fundingRate/{symbol}/{symbol}-fundingRate-{ArchiveFile.Month(month).Start:yyyy-MM}.zip");

    /// <summary>The SHA-256 (lower-case hex) of a <c>.CHECKSUM</c> file, or null when the text holds none.</summary>
    public static string? ParseChecksum(string text)
    {
        var token = text.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return token is { Length: 64 } && token.All(Uri.IsHexDigit) ? token.ToLowerInvariant() : null;
    }

    /// <exception cref="FormatException">A line that is neither the header nor a candle.</exception>
    public static IReadOnlyList<Candle> ParseKlines(string csv)
    {
        var candles = new List<Candle>();
        foreach (var fields in DataLines(csv))
        {
            if (fields.Length < 6)
            {
                throw new FormatException($"Binance-Archiv: Kerzenzeile mit {fields.Length} Spalten.");
            }

            candles.Add(new Candle(ParseTime(fields[0]), ParseDecimal(fields[1]), ParseDecimal(fields[2]), ParseDecimal(fields[3]),
                ParseDecimal(fields[4]), ParseDecimal(fields[5])));
        }

        return candles;
    }

    /// <exception cref="FormatException">A line that is neither the header nor a settlement.</exception>
    public static IReadOnlyList<FundingPoint> ParseFunding(string csv)
    {
        var points = new List<FundingPoint>();
        foreach (var fields in DataLines(csv))
        {
            if (fields.Length < 3)
            {
                throw new FormatException($"Binance-Archiv: Funding-Zeile mit {fields.Length} Spalten.");
            }

            var time = ParseTime(fields[0]);
            points.Add(new FundingPoint(new DateTime(time.Ticks - time.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc), ParseDecimal(fields[2])));
        }

        return points;
    }

    /// <summary>The fields of every non-empty line that starts with a digit - the header (if any) is skipped.</summary>
    private static IEnumerable<string[]> DataLines(string csv)
    {
        foreach (var raw in csv.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            if (!char.IsAsciiDigit(line[0]))
            {
                if (line.StartsWith("open_time", StringComparison.Ordinal) || line.StartsWith("calc_time", StringComparison.Ordinal))
                {
                    continue;
                }

                throw new FormatException($"Binance-Archiv: unerwartete Zeile „{(line.Length > 40 ? line[..40] + "…" : line)}“.");
            }

            yield return line.Split(',');
        }
    }

    private static DateTime ParseTime(string text)
    {
        var value = long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
        var milliseconds = value >= MicrosecondThreshold ? value / 1000 : value;
        return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime;
    }

    private static decimal ParseDecimal(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
