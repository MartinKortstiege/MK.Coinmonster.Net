using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace CryptoManager.Net.TradingView;

/// <summary>
/// SQLite-backed cache for compiled Pine script metadata and study results, so both survive a server
/// restart instead of starting cold every time (previously an in-memory <c>IMemoryCache</c> and the
/// "study" endpoint's 30s HTTP <c>[ResponseCache]</c> - see doc/TradingView-Indikatoren-POC-Plan.md).
/// </summary>
/// <remarks>
/// Deliberately mirrors CoinMonsterMaui.Net's own SQLite caches (<c>CandleCache</c>, <c>IndicatorCache</c>,
/// <c>CoinMetadataCache</c>) rather than the server's usual EF Core + SQL Server persistence
/// (<c>TrackerContext</c>): this is a disposable cache, not durable application data, so the same
/// hand-rolled <c>Microsoft.Data.Sqlite</c> ADO.NET pattern - own file, <c>CREATE TABLE IF NOT EXISTS</c>,
/// one JSON blob column per row - fits better than adding tables/migrations to the main database. Own file
/// rather than a shared one: this runs in a different process (the server) than those caches (a MAUI
/// client), so there is nothing to literally share.
/// </remarks>
public class TradingViewCache
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public TradingViewCache(IOptions<TradingViewOptions> options, IHostEnvironment env)
    {
        var configuredPath = options.Value.CacheDbPath;
        var dbPath = string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine(env.ContentRootPath, "App_Data", "tradingview-cache.db")
            : Path.GetFullPath(configuredPath, env.ContentRootPath);

        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        _connectionString = $"Data Source={dbPath}";
    }

    /// <summary>Reads a cached script by the same (id, requested version) key it was stored under - "last"
    /// and an explicit version are different cache entries, matching <see cref="PineFacadeClient"/>'s own
    /// key.</summary>
    public async Task<PineScriptMetadata?> GetScriptAsync(string pineId, string requestedVersion)
    {
        using var connection = await OpenConnectionAsync();
        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Json FROM PineScripts WHERE PineId = $pineId AND RequestedVersion = $version " +
                           "AND ExpiresAtUtc > $now";
        cmd.Parameters.AddWithValue("$pineId", pineId);
        cmd.Parameters.AddWithValue("$version", requestedVersion);
        cmd.Parameters.AddWithValue("$now", ToUnixSeconds(DateTime.UtcNow));

        var result = await cmd.ExecuteScalarAsync();
        if (result is not string json)
            return null;

        var cached = JsonSerializer.Deserialize<PineScriptMetadata>(json);

        // A row written before PinePlot/Plots existed (or before any future field this same way) has no
        // "Plots" property in its stored JSON at all, so this deserializes to null rather than an empty
        // list - MetadataCacheMinutes defaults to 120, long enough for exactly that stale-schema window to
        // still be "fresh" after a code update. Rather than serve a shape the rest of the pipeline was never
        // written to expect (PineFacadeClient callers assume Plots is always a list, same length as
        // PlotNames), treat it as a miss so FetchAsync repopulates the row with the current shape.
        return cached is not null && cached.Plots is not null && cached.Plots.Count == cached.PlotNames.Count
            ? cached
            : null;
    }

    public async Task SetScriptAsync(string pineId, string requestedVersion, PineScriptMetadata metadata, TimeSpan ttl)
    {
        using var connection = await OpenConnectionAsync();
        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO PineScripts (PineId, RequestedVersion, Json, ExpiresAtUtc)
            VALUES ($pineId, $version, $json, $expires)
            """;
        cmd.Parameters.AddWithValue("$pineId", pineId);
        cmd.Parameters.AddWithValue("$version", requestedVersion);
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(metadata));
        cmd.Parameters.AddWithValue("$expires", ToUnixSeconds(DateTime.UtcNow + ttl));
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Reads a cached study result for the exact request shape (script, symbol, interval, bar
    /// count and history depth all have to match - a different bar count, or a request that pages further
    /// back into history, is a different result).</summary>
    public async Task<TvStudyResult?> GetStudyAsync(TvStudyRequest request)
    {
        using var connection = await OpenConnectionAsync();
        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Json FROM StudyResults " +
                           "WHERE PineId = $pineId AND RequestedVersion = $version AND Symbol = $symbol " +
                           "AND Interval = $interval AND BarCount = $bars AND HistoryBars = $historyBars " +
                           "AND ExpiresAtUtc > $now";
        AddRequestParameters(cmd, request);
        cmd.Parameters.AddWithValue("$now", ToUnixSeconds(DateTime.UtcNow));

        var result = await cmd.ExecuteScalarAsync();
        if (result is not string json)
            return null;

        var cached = JsonSerializer.Deserialize<TvStudyResult>(json);

        // Same stale-schema guard as GetScriptAsync - a row written before Plots existed has none in its
        // stored JSON, so it deserializes to null rather than an empty list. StudyCacheSeconds defaults to
        // only 30s, so the exposure window is small, but the failure mode (rendering silently believing
        // there are no plots) is the same, so it gets the same treatment.
        return cached is not null && cached.Plots is not null && cached.Plots.Count == cached.PlotNames.Count
            ? cached
            : null;
    }

    public async Task SetStudyAsync(TvStudyRequest request, TvStudyResult result, TimeSpan ttl)
    {
        using var connection = await OpenConnectionAsync();
        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO StudyResults
                (PineId, RequestedVersion, Symbol, Interval, BarCount, HistoryBars, Json, ExpiresAtUtc)
            VALUES
                ($pineId, $version, $symbol, $interval, $bars, $historyBars, $json, $expires)
            """;
        AddRequestParameters(cmd, request);
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(result));
        cmd.Parameters.AddWithValue("$expires", ToUnixSeconds(DateTime.UtcNow + ttl));
        await cmd.ExecuteNonQueryAsync();
    }

    private static void AddRequestParameters(SqliteCommand cmd, TvStudyRequest request)
    {
        cmd.Parameters.AddWithValue("$pineId", request.PineId);
        cmd.Parameters.AddWithValue("$version", string.IsNullOrWhiteSpace(request.PineVersion) ? "last" : request.PineVersion);
        cmd.Parameters.AddWithValue("$symbol", request.Symbol);
        cmd.Parameters.AddWithValue("$interval", request.Interval);
        cmd.Parameters.AddWithValue("$bars", request.BarCount);
        cmd.Parameters.AddWithValue("$historyBars", request.HistoryBars);
    }

    private async Task<SqliteConnection> OpenConnectionAsync()
    {
        await EnsureInitializedAsync();
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        return connection;
    }

    private async Task EnsureInitializedAsync()
    {
        if (_initialized)
            return;

        await _initLock.WaitAsync();
        try
        {
            if (_initialized)
                return;

            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS PineScripts (
                    PineId TEXT NOT NULL,
                    RequestedVersion TEXT NOT NULL,
                    Json TEXT NOT NULL,
                    ExpiresAtUtc INTEGER NOT NULL,
                    PRIMARY KEY (PineId, RequestedVersion)
                );
                CREATE TABLE IF NOT EXISTS StudyResults (
                    PineId TEXT NOT NULL,
                    RequestedVersion TEXT NOT NULL,
                    Symbol TEXT NOT NULL,
                    Interval TEXT NOT NULL,
                    BarCount INTEGER NOT NULL,
                    HistoryBars INTEGER NOT NULL DEFAULT 0,
                    Json TEXT NOT NULL,
                    ExpiresAtUtc INTEGER NOT NULL,
                    PRIMARY KEY (PineId, RequestedVersion, Symbol, Interval, BarCount, HistoryBars)
                );
                """;
            await cmd.ExecuteNonQueryAsync();
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private static long ToUnixSeconds(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();
}
