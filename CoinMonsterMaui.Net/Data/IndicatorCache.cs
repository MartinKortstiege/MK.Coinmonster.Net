using System.Text.Json;
using CoinMonsterMaui.Net.Indicators;
using Microsoft.Data.Sqlite;

namespace CoinMonsterMaui.Net.Data
{
    /// <summary>
    /// One row per (symbol, interval), storing that pair's full <see cref="IndicatorCachePayload"/> as a
    /// single JSON text column - see the payload type's own doc comment for why a column-of-arrays JSON
    /// blob was chosen over per-indicator columns or per-candle rows. Lives in the same candles.db file as
    /// <see cref="CandleCache"/> (a separate connection/class, not a shared one - SQLite handles multiple
    /// connections to one file fine for this simple access pattern, and keeping the two caches as separate
    /// classes keeps "raw candles" and "derived indicators" as clearly separate concerns).
    /// </summary>
    public class IndicatorCache
    {
        private readonly string _connectionString;
        private readonly SemaphoreSlim _initLock = new(1, 1);
        private bool _initialized;

        public IndicatorCache(AppConfiguration config)
        {
            var dbPath = Path.Combine(config.DataPath, "candles.db");
            _connectionString = $"Data Source={dbPath}";
        }

        /// <summary>See CandleCache's own doc comment on why every method here runs inside Task.Run -
        /// Microsoft.Data.Sqlite's "Async" methods execute synchronously under the hood, which would
        /// otherwise block MAUI's single UI thread for the duration of every call.</summary>
        public Task<IndicatorCachePayload?> GetAsync(string symbol, TimeSpan interval) =>
            Task.Run(() => GetCoreAsync(symbol, interval));

        public Task SetAsync(string symbol, TimeSpan interval, IndicatorCachePayload payload) =>
            Task.Run(() => SetCoreAsync(symbol, interval, payload));

        private async Task<IndicatorCachePayload?> GetCoreAsync(string symbol, TimeSpan interval)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Json FROM Indicators WHERE Symbol = $symbol AND IntervalMinutes = $interval";
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$interval", IntervalMinutes(interval));

            var result = await cmd.ExecuteScalarAsync();
            if (result == null || result is DBNull)
            {
                return null;
            }

            return JsonSerializer.Deserialize<IndicatorCachePayload>((string)result);
        }

        private async Task SetCoreAsync(string symbol, TimeSpan interval, IndicatorCachePayload payload)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO Indicators (Symbol, IntervalMinutes, Json) VALUES ($symbol, $interval, $json)";
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$interval", IntervalMinutes(interval));
            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(payload));
            await cmd.ExecuteNonQueryAsync();
        }

        private static int IntervalMinutes(TimeSpan interval) => (int)interval.TotalMinutes;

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
                    CREATE TABLE IF NOT EXISTS Indicators (
                        Symbol TEXT NOT NULL,
                        IntervalMinutes INTEGER NOT NULL,
                        Json TEXT NOT NULL,
                        PRIMARY KEY (Symbol, IntervalMinutes)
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
    }
}
