using System.Text.Json;
using CoinMonsterMaui.Net.Models;
using Microsoft.Data.Sqlite;

namespace CoinMonsterMaui.Net.Data
{
    /// <summary>
    /// SQLite-backed cache for TradingView indicator bars (Anker Indikator, Wellenanker - anything whose
    /// study result carries a real plotted time series, not "Liquidation Levels", which has none), meant
    /// for the future MAUI backtesting feature: read whatever historical range is already cached, fetch
    /// only the missing part from the server (via TradingViewService's historyBars) instead of re-pulling
    /// the whole range on every run.
    /// </summary>
    /// <remarks>
    /// Deliberately modeled on <see cref="CandleCache"/> (a row per bar, keyed so a gap can be found and
    /// backfilled precisely) rather than on how <see cref="IndicatorCachePayload"/> used to be persisted
    /// (one JSON blob per symbol/interval, always fully recomputed) - see this class's own analysis:
    /// TradingView data is expensive to fetch (a real network round trip through the server's chart-session
    /// bridge) where the app's own indicators are cheap to recompute locally, so read-back-first with
    /// gap-filling is the right shape here, not "always refetch everything". Lives in the same candles.db
    /// file as CandleCache/IndicatorCache used to (own tables, no interaction between them).
    /// </remarks>
    public class TradingViewIndicatorCache
    {
        private readonly string _connectionString;
        private readonly SemaphoreSlim _initLock = new(1, 1);
        private bool _initialized;

        public TradingViewIndicatorCache(AppConfiguration config)
        {
            var dbPath = Path.Combine(config.DataPath, "candles.db");
            _connectionString = $"Data Source={dbPath}";
        }

        public Task<List<CachedTvBar>> GetRangeAsync(
            string symbol, TimeSpan interval, string pineId, string pineVersion, DateTime fromUtc, DateTime toUtc) =>
            Task.Run(() => GetRangeCoreAsync(symbol, interval, pineId, pineVersion, fromUtc, toUtc));

        public Task<DateTime?> GetEarliestOpenTimeAsync(string symbol, TimeSpan interval, string pineId, string pineVersion) =>
            Task.Run(() => GetEdgeOpenTimeCoreAsync(symbol, interval, pineId, pineVersion, "MIN"));

        public Task<DateTime?> GetLatestOpenTimeAsync(string symbol, TimeSpan interval, string pineId, string pineVersion) =>
            Task.Run(() => GetEdgeOpenTimeCoreAsync(symbol, interval, pineId, pineVersion, "MAX"));

        public Task UpsertBarsAsync(
            string symbol, TimeSpan interval, string pineId, string pineVersion, IEnumerable<ApiTradingViewStudyBar> bars) =>
            Task.Run(() => UpsertBarsCoreAsync(symbol, interval, pineId, pineVersion, bars));

        /// <summary>The script's plot titles/styles, cached once per (pineId, version) so a bar's positional
        /// values can be interpreted (which column is which, line vs. area vs. shapes) purely from what is
        /// already on disk - without this, reading bars back after a restart with no live fetch first would
        /// have numbers but no idea what they mean.</summary>
        public Task<CachedTvScript?> GetScriptAsync(string pineId, string pineVersion) =>
            Task.Run(() => GetScriptCoreAsync(pineId, pineVersion));

        public Task SetScriptAsync(string pineId, string pineVersion, CachedTvScript script) =>
            Task.Run(() => SetScriptCoreAsync(pineId, pineVersion, script));

        private async Task<List<CachedTvBar>> GetRangeCoreAsync(
            string symbol, TimeSpan interval, string pineId, string pineVersion, DateTime fromUtc, DateTime toUtc)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT OpenTime, Json FROM TradingViewBars " +
                               "WHERE Symbol = $symbol AND IntervalMinutes = $interval AND PineId = $pineId " +
                               "AND PineVersion = $version AND OpenTime >= $from AND OpenTime <= $to " +
                               "ORDER BY OpenTime";
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$interval", IntervalMinutes(interval));
            cmd.Parameters.AddWithValue("$pineId", pineId);
            cmd.Parameters.AddWithValue("$version", pineVersion);
            cmd.Parameters.AddWithValue("$from", ToUnixSeconds(fromUtc));
            cmd.Parameters.AddWithValue("$to", ToUnixSeconds(toUtc));

            var result = new List<CachedTvBar>();
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var values = JsonSerializer.Deserialize<decimal?[]>(reader.GetString(1)) ?? [];
                result.Add(new CachedTvBar(FromUnixSeconds(reader.GetInt64(0)), values));
            }

            return result;
        }

        private async Task<DateTime?> GetEdgeOpenTimeCoreAsync(
            string symbol, TimeSpan interval, string pineId, string pineVersion, string aggregate)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT {aggregate}(OpenTime) FROM TradingViewBars " +
                               "WHERE Symbol = $symbol AND IntervalMinutes = $interval AND PineId = $pineId " +
                               "AND PineVersion = $version";
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$interval", IntervalMinutes(interval));
            cmd.Parameters.AddWithValue("$pineId", pineId);
            cmd.Parameters.AddWithValue("$version", pineVersion);

            var result = await cmd.ExecuteScalarAsync();
            return result == null || result is DBNull ? null : FromUnixSeconds(Convert.ToInt64(result));
        }

        private async Task UpsertBarsCoreAsync(
            string symbol, TimeSpan interval, string pineId, string pineVersion, IEnumerable<ApiTradingViewStudyBar> bars)
        {
            var intervalMinutes = IntervalMinutes(interval);

            using var connection = await OpenConnectionAsync();
            using var transaction = connection.BeginTransaction();
            var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "INSERT OR REPLACE INTO TradingViewBars (Symbol, IntervalMinutes, PineId, PineVersion, OpenTime, Json) " +
                               "VALUES ($symbol, $interval, $pineId, $version, $openTime, $json)";

            var symbolParam = AddParameter(cmd, "$symbol");
            var intervalParam = AddParameter(cmd, "$interval");
            var pineIdParam = AddParameter(cmd, "$pineId");
            var versionParam = AddParameter(cmd, "$version");
            var openTimeParam = AddParameter(cmd, "$openTime");
            var jsonParam = AddParameter(cmd, "$json");

            foreach (var bar in bars)
            {
                symbolParam.Value = symbol;
                intervalParam.Value = intervalMinutes;
                pineIdParam.Value = pineId;
                versionParam.Value = pineVersion;
                openTimeParam.Value = ToUnixSeconds(bar.Time);
                jsonParam.Value = JsonSerializer.Serialize(bar.Values.ToArray());
                await cmd.ExecuteNonQueryAsync();
            }

            transaction.Commit();
        }

        private async Task<CachedTvScript?> GetScriptCoreAsync(string pineId, string pineVersion)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Json FROM TradingViewScripts WHERE PineId = $pineId AND PineVersion = $version";
            cmd.Parameters.AddWithValue("$pineId", pineId);
            cmd.Parameters.AddWithValue("$version", pineVersion);

            var result = await cmd.ExecuteScalarAsync();
            return result is string json ? JsonSerializer.Deserialize<CachedTvScript>(json) : null;
        }

        private async Task SetScriptCoreAsync(string pineId, string pineVersion, CachedTvScript script)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO TradingViewScripts (PineId, PineVersion, Json) VALUES ($pineId, $version, $json)";
            cmd.Parameters.AddWithValue("$pineId", pineId);
            cmd.Parameters.AddWithValue("$version", pineVersion);
            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(script));
            await cmd.ExecuteNonQueryAsync();
        }

        private static int IntervalMinutes(TimeSpan interval) => (int)interval.TotalMinutes;

        private static SqliteParameter AddParameter(SqliteCommand cmd, string name)
        {
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = name;
            cmd.Parameters.Add(parameter);
            return parameter;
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
            {
                return;
            }

            await _initLock.WaitAsync();
            try
            {
                if (_initialized)
                {
                    return;
                }

                using var connection = new SqliteConnection(_connectionString);
                await connection.OpenAsync();
                var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS TradingViewBars (
                        Symbol TEXT NOT NULL,
                        IntervalMinutes INTEGER NOT NULL,
                        PineId TEXT NOT NULL,
                        PineVersion TEXT NOT NULL,
                        OpenTime INTEGER NOT NULL,
                        Json TEXT NOT NULL,
                        PRIMARY KEY (Symbol, IntervalMinutes, PineId, PineVersion, OpenTime)
                    );
                    CREATE INDEX IF NOT EXISTS IX_TradingViewBars_Symbol_Interval_Pine_OpenTime
                        ON TradingViewBars(Symbol, IntervalMinutes, PineId, PineVersion, OpenTime);
                    CREATE TABLE IF NOT EXISTS TradingViewScripts (
                        PineId TEXT NOT NULL,
                        PineVersion TEXT NOT NULL,
                        Json TEXT NOT NULL,
                        PRIMARY KEY (PineId, PineVersion)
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

        private static long ToUnixSeconds(DateTime value) => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToUnixTimeSeconds();

        private static DateTime FromUnixSeconds(long value) => DateTimeOffset.FromUnixTimeSeconds(value).UtcDateTime;
    }

    /// <summary>One cached bar's positional values - same shape as ApiTradingViewStudyBar, without the
    /// server DTO's IEnumerable-of-everything looseness.</summary>
    public sealed record CachedTvBar(DateTime Time, decimal?[] Values);

    /// <summary>Enough of a script's metadata to interpret cached bars without a live fetch - see
    /// <see cref="TradingViewIndicatorCache.GetScriptAsync"/>.</summary>
    public sealed record CachedTvScript(string Description, List<string> PlotNames, List<ApiTradingViewPlot> Plots);
}
