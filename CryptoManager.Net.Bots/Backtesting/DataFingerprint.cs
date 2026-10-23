using System.Security.Cryptography;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Backtesting;

/// <summary>
/// SHA-256 over the market data a backtest ran on (ARCHITEKTUR §7.2): interval, count, and per candle open time +
/// OHLC, plus the funding settlements when they were used. Together with config hash, engine version and settings
/// it identifies a run exactly - stage 3 deduplicates and caches runs with it. Decimals are normalized first, so
/// 100.0 and 100 hash identically.
/// </summary>
public static class DataFingerprint
{
    public static string Compute(CandleSeries candles, IReadOnlyList<FundingPoint>? funding = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer = stackalloc byte[8 + 4 * 16];

        BitConverter.TryWriteBytes(buffer, (long)candles.Interval.TotalSeconds);
        BitConverter.TryWriteBytes(buffer[8..], (long)candles.Count);
        hash.AppendData(buffer[..16]);

        for (var i = 0; i < candles.Count; i++)
        {
            BitConverter.TryWriteBytes(buffer, candles.OpenTimeUnix(i));
            WriteDecimal(buffer[8..], candles.Open(i));
            WriteDecimal(buffer[24..], candles.High(i));
            WriteDecimal(buffer[40..], candles.Low(i));
            WriteDecimal(buffer[56..], candles.Close(i));
            hash.AppendData(buffer);
        }

        if (funding is { Count: > 0 })
        {
            BitConverter.TryWriteBytes(buffer, (long)funding.Count);
            hash.AppendData(buffer[..8]);
            foreach (var point in funding)
            {
                BitConverter.TryWriteBytes(buffer, new DateTimeOffset(DateTime.SpecifyKind(point.Time, DateTimeKind.Utc)).ToUnixTimeSeconds());
                WriteDecimal(buffer[8..], point.Rate);
                hash.AppendData(buffer[..24]);
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static void WriteDecimal(Span<byte> destination, decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(DecimalText.Normalize(value), bits);
        for (var i = 0; i < 4; i++)
        {
            BitConverter.TryWriteBytes(destination[(i * 4)..], bits[i]);
        }
    }
}
