using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>When a config change takes effect (decision E6, ARCHITEKTUR §3/§6.3 rule 10).</summary>
public enum FieldClass
{
    /// <summary>Never changeable on an existing bot (exchange, symbol, direction) - a change means a new bot.</summary>
    Identity,

    /// <summary>Changes the order ladder - applied from the NEXT cycle on.</summary>
    Ladder,

    /// <summary>Take profit, stop loss, risk limits - applied immediately.</summary>
    Risk
}

/// <param name="Path">Dotted camelCase JSON path of the changed leaf, e.g. "averaging.stepPct".</param>
public sealed record ConfigFieldChange(string Path, FieldClass FieldClass);

public enum DcaConfigSchemaErrorKind
{
    InvalidJson,
    UnsupportedVersion
}

public sealed class DcaConfigSchemaException(DcaConfigSchemaErrorKind kind, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public DcaConfigSchemaErrorKind Kind { get; } = kind;
}

/// <summary>
/// Versioning, canonical serialization, hashing and field classification of <see cref="DcaBotConfig"/>
/// (ARCHITEKTUR §4.2). The canonical JSON is camelCase, properties in declaration order, enums as strings,
/// decimals invariant without trailing zeros (10.00 and 10 hash identically), nulls written explicitly.
/// </summary>
public static class DcaConfigSchema
{
    /// <summary>2 (DCA-16, 2026-10-28): the "dynamics" block. A reader of v1 would ignore it silently, so v2 is rejected
    /// there instead. Every config hash changed once with it (only test runs existed, decided by the user).</summary>
    public const int CurrentVersion = 2;

    /// <summary>Upgrade steps keyed by the version they upgrade FROM (v -> v+1) - a schema change adds one entry here
    /// instead of breaking stored configs/backtest runs.</summary>
    private static readonly IReadOnlyDictionary<int, Func<JsonObject, JsonObject>> Upgrades =
        new Dictionary<int, Func<JsonObject, JsonObject>>
        {
            // v1 has no dynamics - the same fields, read as the static bot.
            [1] = root => root
        };

    private static readonly (string Prefix, FieldClass FieldClass)[] FieldClassMap =
    [
        ("exchange", FieldClass.Identity),
        ("symbol", FieldClass.Identity),
        ("direction", FieldClass.Identity),
        ("leverage", FieldClass.Ladder),
        ("marginMode", FieldClass.Ladder),
        ("startCondition", FieldClass.Ladder),
        ("baseOrder", FieldClass.Ladder),
        ("averaging", FieldClass.Ladder),
        ("cycleCooldownSeconds", FieldClass.Ladder),
        ("entryGates", FieldClass.Ladder),
        ("takeProfit", FieldClass.Risk),
        ("stopLoss", FieldClass.Risk),
        ("risk", FieldClass.Risk),
        // A running cycle keeps its behaviour; a block that must act sooner gets its own, longer prefix BEFORE this one.
        ("dynamics", FieldClass.Ladder)
    ];

    private const string SchemaVersionPath = "schemaVersion";

    public static JsonSerializerOptions SerializerOptions { get; } = CreateOptions();

    public static string ToCanonicalJson(DcaBotConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return JsonSerializer.Serialize(config, SerializerOptions);
    }

    /// <summary>SHA-256 over the UTF-8 canonical JSON, lowercase hex.</summary>
    public static string ComputeHash(DcaBotConfig config)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ToCanonicalJson(config))));

    /// <summary>
    /// Parses a config of the current or an older schema version (older versions run through <see cref="Upgrades"/>).
    /// A NEWER version than <see cref="CurrentVersion"/> is rejected rather than half-understood.
    /// </summary>
    /// <exception cref="DcaConfigSchemaException">Invalid JSON, missing/invalid schemaVersion, or unsupported version.</exception>
    public static DcaBotConfig Deserialize(string json)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject
                   ?? throw new DcaConfigSchemaException(DcaConfigSchemaErrorKind.InvalidJson, "Die Konfiguration ist kein JSON-Objekt.");
        }
        catch (JsonException ex)
        {
            throw new DcaConfigSchemaException(DcaConfigSchemaErrorKind.InvalidJson, "Die Konfiguration ist kein gültiges JSON.", ex);
        }

        int version;
        try
        {
            version = root[SchemaVersionPath]?.GetValue<int>()
                      ?? throw new DcaConfigSchemaException(DcaConfigSchemaErrorKind.InvalidJson, "Die Konfiguration hat keine schemaVersion.");
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            throw new DcaConfigSchemaException(DcaConfigSchemaErrorKind.InvalidJson, "Die schemaVersion ist keine ganze Zahl.", ex);
        }

        if (version > CurrentVersion)
        {
            throw new DcaConfigSchemaException(DcaConfigSchemaErrorKind.UnsupportedVersion,
                $"Die Konfiguration hat Schema-Version {version}, unterstützt wird höchstens Version {CurrentVersion}.");
        }

        if (version < 1)
        {
            throw new DcaConfigSchemaException(DcaConfigSchemaErrorKind.UnsupportedVersion, $"Ungültige Schema-Version {version}.");
        }

        while (version < CurrentVersion)
        {
            root = Upgrades[version](root);
            version++;
            root[SchemaVersionPath] = version;
        }

        try
        {
            // Indicator conditions in canonical form (I2): a hand-written key order gives the same hash.
            return Gates.IndicatorGates.Normalize(root.Deserialize<DcaBotConfig>(SerializerOptions)
                                                  ?? throw new DcaConfigSchemaException(DcaConfigSchemaErrorKind.InvalidJson, "Die Konfiguration ist leer."));
        }
        catch (JsonException ex)
        {
            throw new DcaConfigSchemaException(DcaConfigSchemaErrorKind.InvalidJson, $"Die Konfiguration ist ungültig: {ex.Message}", ex);
        }
    }

    /// <summary>Field class of a dotted JSON path (leaf or section). Unknown paths throw on purpose: a new config
    /// field must be classified here before it can be used.</summary>
    public static FieldClass GetFieldClass(string path)
    {
        foreach (var (prefix, fieldClass) in FieldClassMap)
        {
            if (path == prefix || path.StartsWith(prefix + ".", StringComparison.Ordinal) || path.StartsWith(prefix + "[", StringComparison.Ordinal))
            {
                return fieldClass;
            }
        }

        throw new ArgumentException($"Config path '{path}' has no field class - add it to DcaConfigSchema.FieldClassMap.", nameof(path));
    }

    /// <summary>Every leaf path whose canonical value differs between the two configs, with its field class,
    /// ordered by path. The schema version itself is not a field change.</summary>
    public static IReadOnlyList<ConfigFieldChange> ClassifyChanges(DcaBotConfig oldConfig, DcaBotConfig newConfig)
    {
        var oldLeaves = FlattenToLeaves(oldConfig);
        var newLeaves = FlattenToLeaves(newConfig);

        return oldLeaves.Keys.Union(newLeaves.Keys)
            .Where(path => path != SchemaVersionPath)
            .Where(path => !oldLeaves.TryGetValue(path, out var oldValue) || !newLeaves.TryGetValue(path, out var newValue) || oldValue != newValue)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => new ConfigFieldChange(path, GetFieldClass(path)))
            .ToList();
    }

    /// <summary>Canonical JSON of the config as dotted-path -> raw JSON leaf value. Arrays use "[i]", empty
    /// objects/arrays are their own leaf.</summary>
    public static IReadOnlyDictionary<string, string> FlattenToLeaves(DcaBotConfig config)
    {
        var leaves = new Dictionary<string, string>(StringComparer.Ordinal);
        Flatten(JsonNode.Parse(ToCanonicalJson(config)), string.Empty, leaves);
        return leaves;
    }

    private static void Flatten(JsonNode? node, string path, Dictionary<string, string> leaves)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj.Count == 0)
                {
                    leaves[path] = "{}";
                }

                foreach (var (key, value) in obj)
                {
                    Flatten(value, path.Length == 0 ? key : $"{path}.{key}", leaves);
                }

                break;
            case JsonArray array:
                if (array.Count == 0)
                {
                    leaves[path] = "[]";
                }

                for (var i = 0; i < array.Count; i++)
                {
                    Flatten(array[i], $"{path}[{i}]", leaves);
                }

                break;
            default:
                leaves[path] = node?.ToJsonString() ?? "null";
                break;
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = false
        };
        options.Converters.Add(new JsonStringEnumConverter());
        options.Converters.Add(new CanonicalDecimalJsonConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

/// <summary>Writes decimals without trailing zeros (scale-normalized), so 10.00m and 10m produce the same canonical
/// JSON and hash. Also used for <c>decimal?</c> (System.Text.Json wraps it automatically).</summary>
internal sealed class CanonicalDecimalJsonConverter : JsonConverter<decimal>
{
    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDecimal();

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options)
        => writer.WriteRawValue(DecimalText.Format(value), skipInputValidation: true);
}
