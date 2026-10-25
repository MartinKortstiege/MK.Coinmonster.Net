using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>An imported configuration file.</summary>
public sealed record DcaConfigFile(string Name, DcaBotConfig Config, string? Note);

/// <summary>
/// One configuration as a self-describing JSON file (story DCA-7 AK 5). Written by the app's export, read by its import
/// and in stage 2 by the server ("auf Server übertragen") - hence here and not in a host.
/// </summary>
public static class DcaConfigExport
{
    /// <summary>Format marker of exported configurations.</summary>
    public const string Format = "coinmonster.dca-config";

    /// <param name="exportedAt">Stamped into the file - passed in, the library has no clock.</param>
    public static string Write(string name, DcaBotConfig config, string? note, DateTime exportedAt)
    {
        ArgumentNullException.ThrowIfNull(config);
        var root = new JsonObject
        {
            ["format"] = Format,
            ["name"] = name,
            ["note"] = note,
            ["exportedAt"] = exportedAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            ["config"] = JsonNode.Parse(DcaConfigSchema.ToCanonicalJson(config))
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Reads an exported file; the configuration goes through <see cref="DcaConfigSchema.Deserialize"/>, so older
    /// schema versions are upgraded and newer ones rejected.</summary>
    /// <exception cref="FormatException">Not an exported configuration or not readable (German message).</exception>
    public static DcaConfigFile Read(string json)
    {
        try
        {
            var root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("Die Datei enthält kein JSON-Objekt.");
            if ((string?)root["format"] != Format || root["config"] is not JsonObject config)
            {
                throw new FormatException("Die Datei ist keine exportierte DCA-Bot-Konfiguration.");
            }

            var parsed = DcaConfigSchema.Deserialize(config.ToJsonString());
            return new DcaConfigFile((string?)root["name"] ?? $"{parsed.Symbol} Import", parsed, (string?)root["note"]);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or DcaConfigSchemaException)
        {
            throw new FormatException($"Die Konfiguration kann nicht gelesen werden: {ex.Message}", ex);
        }
    }
}
