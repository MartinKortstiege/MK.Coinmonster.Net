using System.IO.Compression;
using System.Text.Json;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Backtesting;

/// <summary>
/// Storage form of backtest results (ARCHITEKTUR §7.2: "Details als gzip-JSON"): the same canonical JSON options as
/// configs (camelCase, enums as text, normalized decimals), so a stored result reads back exactly. The metrics are
/// also serializable on their own - lists show them without unpacking cycles, fills and equity curve.
/// </summary>
public static class BacktestResultSerializer
{
    private static JsonSerializerOptions Options => DcaConfigSchema.SerializerOptions;

    public static string Serialize(BacktestResult result) => JsonSerializer.Serialize(result, Options);

    public static BacktestResult Deserialize(string json)
        => JsonSerializer.Deserialize<BacktestResult>(json, Options) ?? throw new JsonException("Leeres Backtest-Ergebnis.");

    public static string SerializeMetrics(BacktestMetrics metrics) => JsonSerializer.Serialize(metrics, Options);

    public static BacktestMetrics DeserializeMetrics(string json)
        => JsonSerializer.Deserialize<BacktestMetrics>(json, Options) ?? throw new JsonException("Leere Kennzahlen.");

    public static string SerializeSettings(BacktestSettings settings) => JsonSerializer.Serialize(settings, Options);

    public static BacktestSettings DeserializeSettings(string json)
        => JsonSerializer.Deserialize<BacktestSettings>(json, Options) ?? throw new JsonException("Leere Backtest-Annahmen.");

    public static byte[] ToGzip(BacktestResult result)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            JsonSerializer.Serialize(gzip, result, Options);
        }

        return buffer.ToArray();
    }

    public static BacktestResult FromGzip(byte[] data)
    {
        using var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<BacktestResult>(gzip, Options) ?? throw new JsonException("Leeres Backtest-Ergebnis.");
    }
}
