using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Trading;

/// <summary>
/// Binance's public USDⓈ-M futures archive on https://data.binance.vision - the ONLY source of backtest candles
/// (decided 2026-10-26, ARCHITEKTUR §12.1a): immutable, checksummed monthly/daily zip files, so a backtest's data
/// fingerprint never depends on a REST answer. File names and CSV layout: <see cref="BinanceArchiveFormat"/>.
/// </summary>
/// <remarks>
/// Plain HTTP, no API key, no SDK. Every download is verified against the file's published SHA-256; a mismatch is
/// retried once (a broken transfer), then reported. Transient network errors and 5xx answers are retried twice.
/// </remarks>
public sealed class BinanceArchiveSource : IPerpArchiveSource
{
    private const string Exchange = "Binance";
    private const int MaxAttempts = 3;
    private static readonly Uri BaseAddress = new("https://data.binance.vision/");
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private readonly HttpClient _http;

    /// <param name="http">Null = an own client with <see cref="BaseAddress"/> (tests and hosts may pass theirs).</param>
    public BinanceArchiveSource(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { BaseAddress = BaseAddress, Timeout = TimeSpan.FromMinutes(2) };
    }

    public IReadOnlyList<string> SupportedExchanges { get; } = [Exchange];

    public DateTime GetArchiveStart(string exchange)
    {
        EnsureSupported(exchange);
        return BinanceArchiveFormat.ArchiveStart;
    }

    public async Task<bool> ExistsAsync(string exchange, string symbol, ArchiveFile file, ArchivePrice price = ArchivePrice.Last, CancellationToken ct = default,
        ArchiveInterval interval = ArchiveInterval.OneMinute)
    {
        EnsureSupported(exchange);
        var path = BinanceArchiveFormat.KlinePath(symbol, file, price, interval);
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Head, path), ct);
        return response.StatusCode != HttpStatusCode.NotFound;
    }

    public async Task<IReadOnlyList<Candle>?> GetCandlesAsync(string exchange, string symbol, ArchiveFile file, ArchivePrice price = ArchivePrice.Last,
        CancellationToken ct = default, ArchiveInterval interval = ArchiveInterval.OneMinute)
    {
        EnsureSupported(exchange);
        var csv = await DownloadCsvAsync(BinanceArchiveFormat.KlinePath(symbol, file, price, interval), ct);
        return csv == null ? null : Parse(() => BinanceArchiveFormat.ParseKlines(csv), symbol, file.Start);
    }

    public async Task<IReadOnlyList<FundingPoint>?> GetFundingAsync(string exchange, string symbol, DateTime month, CancellationToken ct = default)
    {
        EnsureSupported(exchange);
        var csv = await DownloadCsvAsync(BinanceArchiveFormat.FundingPath(symbol, month), ct);
        return csv == null ? null : Parse(() => BinanceArchiveFormat.ParseFunding(csv), symbol, month);
    }

    /// <summary>The CSV inside the zip at <paramref name="path"/>, checksum-verified; null on HTTP 404.</summary>
    private async Task<string?> DownloadCsvAsync(string path, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            // Both at once: every request waits ~0.7 s for its first byte (measured 2026-10-26).
            var zipTask = GetBytesAsync(path, ct);
            var checksumTask = GetBytesAsync(path + ".CHECKSUM", ct);
            var zip = await zipTask;
            var checksumBytes = await checksumTask;
            if (zip == null)
            {
                return null;
            }

            var expected = checksumBytes == null ? null : BinanceArchiveFormat.ParseChecksum(Encoding.ASCII.GetString(checksumBytes));
            if (expected == null)
            {
                // Every file has one so far; without it the zip's own CRC still guards the content.
                System.Diagnostics.Debug.WriteLine($"[BinanceArchive] no checksum for {path}");
            }
            else if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(zip)), expected, StringComparison.Ordinal))
            {
                if (attempt < 2)
                {
                    continue;
                }

                throw new MarketDataException($"Binance-Archiv: Prüfsumme von {Path.GetFileName(path)} stimmt nicht – Datei beschädigt.");
            }

            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            var entry = archive.Entries.FirstOrDefault(e => e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                        ?? throw new MarketDataException($"Binance-Archiv: {Path.GetFileName(path)} enthält keine CSV-Datei.");
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            return await reader.ReadToEndAsync(ct);
        }
    }

    private async Task<byte[]?> GetBytesAsync(string path, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, path), ct);
        return response.StatusCode == HttpStatusCode.NotFound ? null : await response.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>The response (2xx or 404); retries network errors and 5xx, anything else is a MarketDataException.</summary>
    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> request, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            string failure;
            try
            {
                using var message = request();
                var response = await _http.SendAsync(message, HttpCompletionOption.ResponseContentRead, ct);
                if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
                {
                    return response;
                }

                failure = $"Antwort {(int)response.StatusCode} ({response.ReasonPhrase}) für {message.RequestUri}";
                var transient = (int)response.StatusCode >= 500;
                response.Dispose();
                if (!transient)
                {
                    throw new MarketDataException($"Binance-Archiv: {failure}.");
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                failure = ex.Message;
            }

            if (attempt == MaxAttempts)
            {
                throw new MarketDataException($"Binance-Archiv nicht erreichbar: {failure}");
            }

            System.Diagnostics.Debug.WriteLine($"[BinanceArchive] attempt {attempt} failed: {failure}");
            await Task.Delay(RetryDelay, ct);
        }
    }

    private static T Parse<T>(Func<T> parse, string symbol, DateTime period)
    {
        try
        {
            return parse();
        }
        catch (FormatException ex)
        {
            throw new MarketDataException($"Binance-Archiv {symbol} {period:yyyy-MM-dd}: {ex.Message}", ex);
        }
    }

    private static void EnsureSupported(string exchange)
    {
        if (!string.Equals(exchange, Exchange, StringComparison.OrdinalIgnoreCase))
        {
            throw new MarketDataException($"Für {exchange} gibt es kein Kursarchiv – Backtest-Kerzen kommen aus dem Binance-Archiv.");
        }
    }
}
