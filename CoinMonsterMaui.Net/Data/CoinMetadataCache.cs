using CryptoManager.Net.CoinGecko;
using Microsoft.Data.Sqlite;

namespace CoinMonsterMaui.Net.Data
{
    /// <summary>
    /// SQLite-backed cache for CoinGecko coin metadata (name, logo URLs, genesis date, market-cap rank) -
    /// shares the same candles.db file as <see cref="CandleCache"/> (its own separate table, no interaction
    /// between the two) and the same Task.Run-wrapping discipline (see that class's own doc comment for why
    /// the wrapping matters on MAUI's single UI thread). Keyed by the
    /// coin's lowercase ticker symbol (CoinGecko's own casing, e.g. "btc") rather than a trading-pair symbol,
    /// since this data is about the COIN, not any one exchange listing of it - the same "btc" row backs the
    /// watchlist row for Binance-BTC-USDT today and would back any other exchange's BTC listing later.
    /// </summary>
    public class CoinMetadataCache
    {
        private readonly string _connectionString;
        private readonly SemaphoreSlim _initLock = new(1, 1);
        private bool _initialized;

        public CoinMetadataCache(AppConfiguration config)
        {
            var dbPath = Path.Combine(config.DataPath, "candles.db");
            _connectionString = $"Data Source={dbPath}";
        }

        public Task<CoinMetadata?> GetAsync(string symbol) => Task.Run(() => GetCoreAsync(symbol));

        public Task<IReadOnlyDictionary<string, CoinMetadata>> GetManyAsync(IEnumerable<string> symbols) =>
            Task.Run(() => GetManyCoreAsync(symbols));

        /// <summary>Of the given symbols, which have no cached row at all, or one older than
        /// <paramref name="maxAge"/> - the set worth spending a CoinGecko request on.</summary>
        public Task<IReadOnlyList<string>> GetSymbolsNeedingRefreshAsync(IEnumerable<string> symbols, TimeSpan maxAge) =>
            Task.Run(() => GetSymbolsNeedingRefreshCoreAsync(symbols, maxAge));

        public Task UpsertAsync(CoinMetadata metadata) => Task.Run(() => UpsertCoreAsync(metadata));

        private async Task<CoinMetadata?> GetCoreAsync(string symbol)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Symbol, CoinGeckoId, Name, MarketCapRank, GenesisDate, ImageThumb, ImageSmall, ImageLarge, FetchedAtUtc " +
                               "FROM CoinMetadata WHERE Symbol = $symbol";
            cmd.Parameters.AddWithValue("$symbol", Normalize(symbol));
            using var reader = await cmd.ExecuteReaderAsync();
            return await reader.ReadAsync() ? ReadRow(reader) : null;
        }

        private async Task<IReadOnlyDictionary<string, CoinMetadata>> GetManyCoreAsync(IEnumerable<string> symbols)
        {
            var wanted = symbols.Select(Normalize).Distinct().ToArray();
            var result = new Dictionary<string, CoinMetadata>(StringComparer.OrdinalIgnoreCase);
            if (wanted.Length == 0)
            {
                return result;
            }

            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            var paramNames = wanted.Select((_, i) => $"$s{i}").ToArray();
            cmd.CommandText = "SELECT Symbol, CoinGeckoId, Name, MarketCapRank, GenesisDate, ImageThumb, ImageSmall, ImageLarge, FetchedAtUtc " +
                               $"FROM CoinMetadata WHERE Symbol IN ({string.Join(",", paramNames)})";
            for (var i = 0; i < wanted.Length; i++)
            {
                cmd.Parameters.AddWithValue(paramNames[i], wanted[i]);
            }

            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var row = ReadRow(reader);
                result[row.Symbol] = row;
            }

            return result;
        }

        private async Task<IReadOnlyList<string>> GetSymbolsNeedingRefreshCoreAsync(IEnumerable<string> symbols, TimeSpan maxAge)
        {
            var wanted = symbols.Select(Normalize).Distinct().ToArray();
            if (wanted.Length == 0)
            {
                return [];
            }

            var fresh = await GetManyCoreAsync(wanted);
            var cutoff = DateTime.UtcNow - maxAge;
            return wanted
                .Where(s => !fresh.TryGetValue(s, out var existing) || existing.FetchedAtUtc < cutoff)
                .ToArray();
        }

        private async Task UpsertCoreAsync(CoinMetadata metadata)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT OR REPLACE INTO CoinMetadata
                    (Symbol, CoinGeckoId, Name, MarketCapRank, GenesisDate, ImageThumb, ImageSmall, ImageLarge, FetchedAtUtc)
                VALUES
                    ($symbol, $coinGeckoId, $name, $marketCapRank, $genesisDate, $imageThumb, $imageSmall, $imageLarge, $fetchedAtUtc)
                """;
            cmd.Parameters.AddWithValue("$symbol", Normalize(metadata.Symbol));
            cmd.Parameters.AddWithValue("$coinGeckoId", metadata.CoinGeckoId);
            cmd.Parameters.AddWithValue("$name", metadata.Name);
            cmd.Parameters.AddWithValue("$marketCapRank", (object?)metadata.MarketCapRank ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$genesisDate", metadata.GenesisDate == null ? DBNull.Value : ToUnixSeconds(metadata.GenesisDate.Value));
            cmd.Parameters.AddWithValue("$imageThumb", (object?)metadata.Image?.Thumb ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$imageSmall", (object?)metadata.Image?.Small ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$imageLarge", (object?)metadata.Image?.Large ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$fetchedAtUtc", ToUnixSeconds(metadata.FetchedAtUtc));
            await cmd.ExecuteNonQueryAsync();
        }

        private static CoinMetadata ReadRow(SqliteDataReader reader) => new()
        {
            Symbol = reader.GetString(0),
            CoinGeckoId = reader.GetString(1),
            Name = reader.GetString(2),
            MarketCapRank = reader.IsDBNull(3) ? null : reader.GetInt32(3),
            GenesisDate = reader.IsDBNull(4) ? null : FromUnixSeconds(reader.GetInt64(4)),
            Image = reader.IsDBNull(5) && reader.IsDBNull(6) && reader.IsDBNull(7)
                ? null
                : new CoinImageUrls
                {
                    Thumb = reader.IsDBNull(5) ? null : reader.GetString(5),
                    Small = reader.IsDBNull(6) ? null : reader.GetString(6),
                    Large = reader.IsDBNull(7) ? null : reader.GetString(7),
                },
            FetchedAtUtc = FromUnixSeconds(reader.GetInt64(8)),
        };

        private static string Normalize(string symbol) => symbol.Trim().ToLowerInvariant();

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
                    CREATE TABLE IF NOT EXISTS CoinMetadata (
                        Symbol TEXT PRIMARY KEY,
                        CoinGeckoId TEXT NOT NULL,
                        Name TEXT NOT NULL,
                        MarketCapRank INTEGER,
                        GenesisDate INTEGER,
                        ImageThumb TEXT,
                        ImageSmall TEXT,
                        ImageLarge TEXT,
                        FetchedAtUtc INTEGER NOT NULL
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
}
