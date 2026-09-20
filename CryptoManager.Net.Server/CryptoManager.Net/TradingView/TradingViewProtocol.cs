using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CryptoManager.Net.TradingView;

/// <summary>
/// The wire format of TradingView's chart socket.
/// </summary>
/// <remarks>
/// Despite the "/socket.io/websocket" endpoint this is not Socket.IO. Every frame is
/// <c>~m~{byteLength}~m~{json}</c>, and several frames can arrive in one WebSocket message. Heartbeats come
/// as <c>~m~N~m~~h~N</c> and have to be echoed back unchanged or the server drops the connection after
/// roughly 20 seconds.
/// </remarks>
internal static class TradingViewProtocol
{
    private static readonly Regex EnvelopeRegex = new(@"~m~\d+~m~", RegexOptions.Compiled);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        // TradingView's own client sends compact JSON; keeping it identical avoids surprises with the
        // length prefix.
        WriteIndented = false
    };

    /// <summary>Wraps a method call in the length prefixed envelope.</summary>
    public static string Encode(string method, params object?[] arguments)
    {
        var json = JsonSerializer.Serialize(new { m = method, p = arguments }, SerializerOptions);
        return $"~m~{Encoding.UTF8.GetByteCount(json)}~m~{json}";
    }

    /// <summary>Whether a raw message is (or contains) a heartbeat that has to be mirrored.</summary>
    public static bool IsHeartbeat(string raw) => raw.Contains("~h~", StringComparison.Ordinal);

    /// <summary>
    /// Splits a raw message into its JSON frames. Frames without an "m" field (heartbeats, session
    /// handshakes) are skipped.
    /// </summary>
    public static IEnumerable<(string Method, JsonElement Payload)> Decode(string raw)
    {
        foreach (var part in EnvelopeRegex.Split(raw))
        {
            if (string.IsNullOrWhiteSpace(part) || part.StartsWith("~h~", StringComparison.Ordinal))
                continue;

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(part);
            }
            catch (JsonException)
            {
                continue;
            }

            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("m", out var method)
                || method.ValueKind != JsonValueKind.String)
                continue;

            var payload = document.RootElement.TryGetProperty("p", out var p) ? p.Clone() : default;
            yield return (method.GetString()!, payload);
        }
    }

    /// <summary>
    /// Translates the intervals used across this solution ("1h", "4h", "1d") into TradingView resolutions
    /// ("60", "240", "1D"). Values that already look like a resolution are passed through.
    /// </summary>
    public static string ToResolution(string interval)
    {
        // Case matters here and nowhere else: "1M" is a month, "1m" is a minute. Everything else is
        // compared case-insensitively.
        if (interval == "1M")
            return "1M";

        return interval.ToLowerInvariant() switch
        {
            "1m" => "1",
            "3m" => "3",
            "5m" => "5",
            "15m" => "15",
            "30m" => "30",
            "1h" => "60",
            "2h" => "120",
            "4h" => "240",
            "6h" => "360",
            "12h" => "720",
            "1d" => "1D",
            "1w" => "1W",
            _ => interval
        };
    }
}
