using CoinMonsterMaui.Net.Models;
using Microsoft.Data.Sqlite;

namespace CoinMonsterMaui.Net.Data
{
    /// <summary>
    /// Replaces CryptoSeeker.Net's flat-JSON, one-file-per-symbol-per-interval RepositoryService (which
    /// rewrote the ENTIRE file on every read/write with no retention - the cause of a 2.15GB single-symbol
    /// 1-minute cache file found earlier). Caches each (symbol, interval) pair's most recent candles
    /// directly - NOT a "store only 1m, derive the rest" design (that was tried first, but meant a coarse
    /// interval like 4h needed tens of thousands of 1-minute candles paginated in before showing anything,
    /// reported live as very slow initial loads). Every upsert immediately trims that one (symbol, interval)
    /// down to a configurable retention window in days (see
    /// <see cref="AppConfiguration.CandleCacheRetentionDays"/> - deliberately days rather than a raw row
    /// count, so it's something a user editing AppSettings.json can reason about directly), so storage per
    /// symbol stays bounded. SQLite (via Microsoft.Data.Sqlite +
    /// SQLitePCLRaw.bundle_e_sqlite3) is the standard cross-platform embedded DB for MAUI (Android/iOS/
    /// Windows all supported by the same bundle).
    /// </summary>
    public class CandleCache
    {
        /// <summary>Used when an interval is missing from <see cref="AppConfiguration.CandleCacheRetentionDays"/>
        /// entirely - keeps behavior sane for a malformed AppSettings.json rather than silently disabling
        /// pruning for that interval.</summary>
        public const double DefaultRetentionDays = 30;

        private const string LastCleanupMetaKey = "LastCleanupUtc";

        private readonly AppConfiguration _config;
        private readonly string _connectionString;
        private readonly SemaphoreSlim _initLock = new(1, 1);
        private bool _initialized;

        public CandleCache(AppConfiguration config)
        {
            _config = config;
            var dbPath = Path.Combine(config.DataPath, "candles.db");
            _connectionString = $"Data Source={dbPath}";
        }

        /// <summary>
        /// Every public method here runs its actual SQLite work inside <see cref="Task.Run(Func{Task})"/>.
        /// Microsoft.Data.Sqlite's "Async" methods are not real async I/O (SQLite's C API is inherently
        /// synchronous) - they execute synchronously and just wrap the result in an already-completed Task.
        /// In MAUI's BlazorWebView there is only one UI thread with a SynchronizationContext, so without
        /// this wrapping every `await cmd.ExecuteXAsync()` below actually blocks that UI thread for its
        /// full duration - with the backfill loop in AppChartDataProvider.EnsureCoverageAsync running up
        /// to 20 insert+prune round-trips back to back, this was reported live as the UI becoming partially
        /// unresponsive while candles were loading. Task.Run moves all of it onto a thread-pool thread.
        /// </summary>
        public Task<List<ApiKline>> GetRangeAsync(string symbol, TimeSpan interval, DateTime fromUtc, DateTime toUtc) =>
            Task.Run(() => GetRangeCoreAsync(symbol, interval, fromUtc, toUtc));

        public Task<DateTime?> GetLatestOpenTimeAsync(string symbol, TimeSpan interval) =>
            Task.Run(() => GetLatestOpenTimeCoreAsync(symbol, interval));

        /// <summary>The oldest candle currently cached for (symbol, interval), or null if none is cached
        /// yet. Used to detect when a caller asks for history older than what the bounded cache holds, so
        /// that older range can be fetched straight from the server instead of silently coming back empty -
        /// see AppChartDataProvider.GetCandlesAsync.</summary>
        public Task<DateTime?> GetEarliestOpenTimeAsync(string symbol, TimeSpan interval) =>
            Task.Run(() => GetEarliestOpenTimeCoreAsync(symbol, interval));

        /// <summary>Deletes every cached candle for (symbol, interval) from <paramref name="fromInclusive"/>
        /// onward - backs the chart's manual refresh button (AppChartDataProvider.RefreshAsync): the next
        /// EnsureCoverageAsync call finds nothing cached there anymore and re-fetches from the server instead
        /// of handing back whatever (possibly stale/wrong) rows were already sitting in the cache.</summary>
        public Task DeleteFromAsync(string symbol, TimeSpan interval, DateTime fromInclusive) =>
            Task.Run(() => DeleteFromCoreAsync(symbol, interval, fromInclusive));

        /// <summary>Upserts the given candles, then deletes any (symbol, interval) rows older than the
        /// configured retention window per <see cref="AppConfiguration.CandleCacheRetentionDays"/> (or skips
        /// trimming entirely if that interval is configured to 0/negative - the "never delete" sentinel) -
        /// the whole point of caching per-interval instead of only 1m: this stays cheap and bounded no matter
        /// how long a symbol has been viewed, without needing a separate cache-wide sweep for the common
        /// case.</summary>
        public Task UpsertAsync(string symbol, TimeSpan interval, IEnumerable<ApiKline> candles) =>
            Task.Run(() => UpsertCoreAsync(symbol, interval, candles));

        /// <summary>
        /// Runs the broader, cache-wide cleanup sweep if enough days have passed since it last ran (per
        /// <see cref="AppConfiguration.CandleCacheCleanupIntervalDays"/>) - meant to be called once per app
        /// start. This is deliberately separate from <see cref="UpsertAsync"/>'s own per-write trim: that
        /// trim only ever touches the one (symbol, interval) pair just written, so a symbol the user stops
        /// viewing, or an interval whose configured limit gets lowered in config.json, would otherwise sit
        /// above its new limit indefinitely. This sweeps every symbol for every configured interval in one
        /// pass instead, which is too expensive to run on every single write.
        /// </summary>
        public Task RunScheduledCleanupIfDueAsync() => Task.Run(RunScheduledCleanupIfDueCoreAsync);

        private async Task<List<ApiKline>> GetRangeCoreAsync(string symbol, TimeSpan interval, DateTime fromUtc, DateTime toUtc)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT OpenTime, Open, High, Low, Close, Volume FROM Candles " +
                               "WHERE Symbol = $symbol AND IntervalMinutes = $interval AND OpenTime >= $from AND OpenTime <= $to " +
                               "ORDER BY OpenTime";
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$interval", IntervalMinutes(interval));
            cmd.Parameters.AddWithValue("$from", ToUnixSeconds(fromUtc));
            cmd.Parameters.AddWithValue("$to", ToUnixSeconds(toUtc));

            var result = new List<ApiKline>();
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                result.Add(new ApiKline
                {
                    OpenTime = FromUnixSeconds(reader.GetInt64(0)),
                    OpenPrice = (decimal)reader.GetDouble(1),
                    HighPrice = (decimal)reader.GetDouble(2),
                    LowPrice = (decimal)reader.GetDouble(3),
                    ClosePrice = (decimal)reader.GetDouble(4),
                    Volume = (decimal)reader.GetDouble(5)
                });
            }

            return result;
        }

        private async Task<DateTime?> GetLatestOpenTimeCoreAsync(string symbol, TimeSpan interval)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT MAX(OpenTime) FROM Candles WHERE Symbol = $symbol AND IntervalMinutes = $interval";
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$interval", IntervalMinutes(interval));
            var result = await cmd.ExecuteScalarAsync();
            return result == null || result is DBNull ? null : FromUnixSeconds(Convert.ToInt64(result));
        }

        private async Task<DateTime?> GetEarliestOpenTimeCoreAsync(string symbol, TimeSpan interval)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT MIN(OpenTime) FROM Candles WHERE Symbol = $symbol AND IntervalMinutes = $interval";
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$interval", IntervalMinutes(interval));
            var result = await cmd.ExecuteScalarAsync();
            return result == null || result is DBNull ? null : FromUnixSeconds(Convert.ToInt64(result));
        }

        private async Task DeleteFromCoreAsync(string symbol, TimeSpan interval, DateTime fromInclusive)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM Candles WHERE Symbol = $symbol AND IntervalMinutes = $interval AND OpenTime >= $from";
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$interval", IntervalMinutes(interval));
            cmd.Parameters.AddWithValue("$from", ToUnixSeconds(fromInclusive));
            await cmd.ExecuteNonQueryAsync();
        }

        private async Task UpsertCoreAsync(string symbol, TimeSpan interval, IEnumerable<ApiKline> candles)
        {
            var intervalMinutes = IntervalMinutes(interval);

            using var connection = await OpenConnectionAsync();
            using var transaction = connection.BeginTransaction();
            var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "INSERT OR REPLACE INTO Candles (Symbol, IntervalMinutes, OpenTime, Open, High, Low, Close, Volume) " +
                               "VALUES ($symbol, $interval, $openTime, $open, $high, $low, $close, $volume)";

            var symbolParam = AddParameter(cmd, "$symbol");
            var intervalParam = AddParameter(cmd, "$interval");
            var openTimeParam = AddParameter(cmd, "$openTime");
            var openParam = AddParameter(cmd, "$open");
            var highParam = AddParameter(cmd, "$high");
            var lowParam = AddParameter(cmd, "$low");
            var closeParam = AddParameter(cmd, "$close");
            var volumeParam = AddParameter(cmd, "$volume");

            foreach (var candle in candles)
            {
                symbolParam.Value = symbol;
                intervalParam.Value = intervalMinutes;
                openTimeParam.Value = ToUnixSeconds(candle.OpenTime);
                openParam.Value = (double)candle.OpenPrice;
                highParam.Value = (double)candle.HighPrice;
                lowParam.Value = (double)candle.LowPrice;
                closeParam.Value = (double)candle.ClosePrice;
                volumeParam.Value = (double)candle.Volume;
                await cmd.ExecuteNonQueryAsync();
            }

            var retentionDays = GetRetentionDaysForInterval(intervalMinutes);
            if (retentionDays > 0)
            {
                var pruneCmd = connection.CreateCommand();
                pruneCmd.Transaction = transaction;
                pruneCmd.CommandText = "DELETE FROM Candles WHERE Symbol = $symbol AND IntervalMinutes = $interval AND OpenTime < $cutoff";
                pruneCmd.Parameters.AddWithValue("$symbol", symbol);
                pruneCmd.Parameters.AddWithValue("$interval", intervalMinutes);
                pruneCmd.Parameters.AddWithValue("$cutoff", ToUnixSeconds(DateTime.UtcNow.AddDays(-retentionDays)));
                await pruneCmd.ExecuteNonQueryAsync();
            }

            transaction.Commit();
        }

        private async Task RunScheduledCleanupIfDueCoreAsync()
        {
            using var connection = await OpenConnectionAsync();

            var lastCleanup = await GetMetaDateAsync(connection, LastCleanupMetaKey);
            var intervalDays = Math.Clamp(_config.CandleCacheCleanupIntervalDays, 1, 10000);
            if (lastCleanup != null && (DateTime.UtcNow - lastCleanup.Value).TotalDays < intervalDays)
            {
                return;
            }

            foreach (var minutes in ChartIntervals.MinutesToKey.Keys)
            {
                var retentionDays = GetRetentionDaysForInterval(minutes);
                if (retentionDays <= 0)
                {
                    continue;
                }

                // Sweeps ALL symbols for this one interval in a single query (unlike UpsertAsync's prune,
                // which is scoped to the one symbol just written) - catches symbols not currently being
                // viewed/updated and any interval whose retention was lowered since it was last written.
                var cmd = connection.CreateCommand();
                cmd.CommandText = "DELETE FROM Candles WHERE IntervalMinutes = $interval AND OpenTime < $cutoff";
                cmd.Parameters.AddWithValue("$interval", minutes);
                cmd.Parameters.AddWithValue("$cutoff", ToUnixSeconds(DateTime.UtcNow.AddDays(-retentionDays)));
                await cmd.ExecuteNonQueryAsync();
            }

            await SetMetaDateAsync(connection, LastCleanupMetaKey, DateTime.UtcNow);
        }

        private double GetRetentionDaysForInterval(int intervalMinutes)
        {
            if (ChartIntervals.MinutesToKey.TryGetValue(intervalMinutes, out var key) &&
                _config.CandleCacheRetentionDays.TryGetValue(key, out var configured))
            {
                return configured;
            }

            return DefaultRetentionDays;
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
                    CREATE TABLE IF NOT EXISTS Candles (
                        Symbol TEXT NOT NULL,
                        IntervalMinutes INTEGER NOT NULL,
                        OpenTime INTEGER NOT NULL,
                        Open REAL NOT NULL,
                        High REAL NOT NULL,
                        Low REAL NOT NULL,
                        Close REAL NOT NULL,
                        Volume REAL NOT NULL,
                        PRIMARY KEY (Symbol, IntervalMinutes, OpenTime)
                    );
                    CREATE INDEX IF NOT EXISTS IX_Candles_Symbol_Interval_OpenTime ON Candles(Symbol, IntervalMinutes, OpenTime);
                    CREATE TABLE IF NOT EXISTS Meta (
                        Key TEXT PRIMARY KEY,
                        Value TEXT NOT NULL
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

        private static async Task<DateTime?> GetMetaDateAsync(SqliteConnection connection, string key)
        {
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Value FROM Meta WHERE Key = $key";
            cmd.Parameters.AddWithValue("$key", key);
            var result = await cmd.ExecuteScalarAsync();
            return result == null || result is DBNull ? null : FromUnixSeconds(Convert.ToInt64((string)result));
        }

        private static async Task SetMetaDateAsync(SqliteConnection connection, string key, DateTime value)
        {
            var cmd = connection.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO Meta (Key, Value) VALUES ($key, $value)";
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$value", ToUnixSeconds(value).ToString());
            await cmd.ExecuteNonQueryAsync();
        }

        private static long ToUnixSeconds(DateTime value) => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToUnixTimeSeconds();

        private static DateTime FromUnixSeconds(long value) => DateTimeOffset.FromUnixTimeSeconds(value).UtcDateTime;
    }
}
