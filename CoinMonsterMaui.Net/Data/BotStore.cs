using System.Globalization;
using System.Text.Json;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using Microsoft.Data.Sqlite;

namespace CoinMonsterMaui.Net.Data
{
    /// <summary>A saved bot configuration ("Konfigurationen" tab).</summary>
    public sealed record StoredBotConfig(long Id, string Name, DcaBotConfig Config, string ConfigHash, string? Note, DateTime CreatedAt, DateTime UpdatedAt);

    /// <summary>A stored backtest run without its details (cycles, fills, equity curve) - enough for lists and the
    /// comparison table; <see cref="BotStore.GetRunResultAsync"/> unpacks the rest.</summary>
    public sealed record StoredBacktestRun(
        long Id,
        long? ConfigId,
        string Name,
        DcaBotConfig Config,
        string ConfigHash,
        string EngineVersion,
        string DataFingerprint,
        string RunKey,
        DateTime From,
        DateTime To,
        BacktestSettings Settings,
        BacktestMetrics Metrics,
        decimal Score,
        string ScorerVersion,
        long DurationMs,
        DateTime CreatedAt);

    /// <summary>
    /// The user's DCA data in its own SQLite file <c>bots.db</c> (story DCA-7, ARCHITEKTUR §7.4): saved configurations
    /// and backtest runs with everything needed to reproduce them (§7.2). Separate from backtest.db on purpose -
    /// market data there can be deleted and reloaded at any time, this is user data.
    /// </summary>
    /// <remarks>Same access pattern as <see cref="BacktestDataStore"/>: a connection per call, all work in Task.Run
    /// (Microsoft.Data.Sqlite's async API is synchronous and would block the BlazorWebView's UI thread), schema
    /// migrations by PRAGMA user_version. Times are unix seconds, decimals invariant TEXT. Schema 2 (O3) adds the
    /// optimizer's tables (<c>BotStore.Optimization.cs</c>), schema 3 (O4) the columns of its robustness checks, schema 4
    /// the mark of the template's own evaluation (comparison with the panel's setting), schema 5 the saved configurations
    /// rewritten as config schema v2 (DCA-16), schema 6 variant, dynamics blocks and static twin of optimizer candidates
    /// (DCA-19).</remarks>
    public sealed partial class BotStore
    {
        /// <summary>6 (DCA-19): per optimizer candidate its variant (static/dynamic), its acting dynamics blocks, whether it is
        /// a static twin, and per dynamic finalist/template its twin's figures.</summary>
        public const int CurrentSchemaVersion = 6;

        private readonly string _connectionString;
        private readonly SemaphoreSlim _initLock = new(1, 1);
        private bool _initialized;

        public BotStore(string dataPath)
        {
            _connectionString = $"Data Source={Path.Combine(dataPath, "bots.db")}";
        }

        // ============================================================================ configurations

        public Task<IReadOnlyList<StoredBotConfig>> GetConfigsAsync() => Task.Run<IReadOnlyList<StoredBotConfig>>(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, ConfigJson, ConfigHash, Note, CreatedAt, UpdatedAt FROM BotConfigs ORDER BY UpdatedAt DESC, Id DESC";
            var list = new List<StoredBotConfig>();
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(ReadConfig(reader));
            }

            return list;
        });

        public Task<StoredBotConfig?> GetConfigAsync(long id) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, ConfigJson, ConfigHash, Note, CreatedAt, UpdatedAt FROM BotConfigs WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = await cmd.ExecuteReaderAsync();
            return await reader.ReadAsync() ? ReadConfig(reader) : null;
        });

        public Task<StoredBotConfig> InsertConfigAsync(string name, DcaBotConfig config, string? note = null) => Task.Run(async () =>
        {
            var now = DateTime.UtcNow;
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText =
                "INSERT INTO BotConfigs (Name, Exchange, Symbol, Direction, ConfigJson, SchemaVersion, ConfigHash, Note, CreatedAt, UpdatedAt) " +
                "VALUES ($name, $exchange, $symbol, $direction, $json, $schema, $hash, $note, $now, $now); SELECT last_insert_rowid();";
            AddConfigParameters(cmd, name, config, note, now);
            var id = (long)(await cmd.ExecuteScalarAsync())!;
            return new StoredBotConfig(id, name, config, DcaConfigSchema.ComputeHash(config), note, Trim(now), Trim(now));
        });

        /// <summary>Overwrites config, name and note of an existing entry.</summary>
        public Task UpdateConfigAsync(long id, string name, DcaBotConfig config, string? note) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText =
                "UPDATE BotConfigs SET Name = $name, Exchange = $exchange, Symbol = $symbol, Direction = $direction, ConfigJson = $json, " +
                "SchemaVersion = $schema, ConfigHash = $hash, Note = $note, UpdatedAt = $now WHERE Id = $id";
            AddConfigParameters(cmd, name, config, note, DateTime.UtcNow);
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
        });

        public Task RenameConfigAsync(long id, string name) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE BotConfigs SET Name = $name, UpdatedAt = $now WHERE Id = $id";
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$now", ToUnix(DateTime.UtcNow));
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
        });

        public async Task<StoredBotConfig?> DuplicateConfigAsync(long id)
        {
            var original = await GetConfigAsync(id);
            return original == null ? null : await InsertConfigAsync($"{original.Name} (Kopie)", original.Config, original.Note);
        }

        /// <summary>Deletes the configuration; its backtest runs stay (they carry their own config snapshot).</summary>
        public Task DeleteConfigAsync(long id) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            using var transaction = connection.BeginTransaction();
            var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "UPDATE BacktestRuns SET ConfigId = NULL WHERE ConfigId = $id; DELETE FROM BotConfigs WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
            transaction.Commit();
        });

        // ============================================================================ backtest runs

        public Task<StoredBacktestRun?> FindRunByKeyAsync(string runKey) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT {RunColumns} FROM BacktestRuns WHERE RunKey = $key";
            cmd.Parameters.AddWithValue("$key", runKey);
            using var reader = await cmd.ExecuteReaderAsync();
            return await reader.ReadAsync() ? ReadRun(reader) : null;
        });

        public Task<StoredBacktestRun?> GetRunAsync(long id) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT {RunColumns} FROM BacktestRuns WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = await cmd.ExecuteReaderAsync();
            return await reader.ReadAsync() ? ReadRun(reader) : null;
        });

        public Task<IReadOnlyList<StoredBacktestRun>> GetRunsAsync() => Task.Run<IReadOnlyList<StoredBacktestRun>>(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT {RunColumns} FROM BacktestRuns ORDER BY CreatedAt DESC, Id DESC";
            var list = new List<StoredBacktestRun>();
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(ReadRun(reader));
            }

            return list;
        });

        /// <summary>Stores a finished run. A run with the same <see cref="BacktestRunKey"/> already stored is returned
        /// instead - identical inputs give identical results.</summary>
        public Task<StoredBacktestRun> InsertRunAsync(long? configId, string name, DcaBotConfig config, BacktestResult result, decimal score,
            string scorerVersion, long durationMs) => Task.Run(async () =>
        {
            var runKey = BacktestRunKey.Of(result);
            if (await FindRunByKeyAsync(runKey) is { } existing)
            {
                return existing;
            }

            var now = DateTime.UtcNow;
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText =
                "INSERT INTO BacktestRuns (ConfigId, Name, Exchange, Symbol, Direction, ConfigJson, SchemaVersion, ConfigHash, EngineVersion, DataFingerprint, " +
                "  RunKey, FromTime, ToTime, Candles, SettingsJson, RulesJson, MetricsJson, Score, ScorerVersion, DetailsGz, DurationMs, CreatedAt) " +
                "VALUES ($configId, $name, $exchange, $symbol, $direction, $json, $schema, $hash, $engine, $fingerprint, " +
                "  $key, $from, $to, $candles, $settings, $rules, $metrics, $score, $scorer, $details, $duration, $now); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$configId", (object?)configId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$exchange", config.Exchange);
            cmd.Parameters.AddWithValue("$symbol", config.Symbol);
            cmd.Parameters.AddWithValue("$direction", config.Direction.ToString());
            cmd.Parameters.AddWithValue("$json", DcaConfigSchema.ToCanonicalJson(config));
            cmd.Parameters.AddWithValue("$schema", config.SchemaVersion);
            cmd.Parameters.AddWithValue("$hash", result.Info.ConfigHash ?? DcaConfigSchema.ComputeHash(config));
            cmd.Parameters.AddWithValue("$engine", result.Info.EngineVersion);
            cmd.Parameters.AddWithValue("$fingerprint", result.Info.DataFingerprint);
            cmd.Parameters.AddWithValue("$key", runKey);
            cmd.Parameters.AddWithValue("$from", ToUnix(result.Info.From));
            cmd.Parameters.AddWithValue("$to", ToUnix(result.Info.To));
            cmd.Parameters.AddWithValue("$candles", result.Info.Candles);
            cmd.Parameters.AddWithValue("$settings", BacktestResultSerializer.SerializeSettings(result.Info.Settings));
            cmd.Parameters.AddWithValue("$rules", JsonSerializer.Serialize(result.Info.Rules, DcaConfigSchema.SerializerOptions));
            cmd.Parameters.AddWithValue("$metrics", BacktestResultSerializer.SerializeMetrics(result.Metrics));
            cmd.Parameters.AddWithValue("$score", score.ToString(CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$scorer", scorerVersion);
            cmd.Parameters.AddWithValue("$details", BacktestResultSerializer.ToGzip(result));
            cmd.Parameters.AddWithValue("$duration", durationMs);
            cmd.Parameters.AddWithValue("$now", ToUnix(now));
            var id = (long)(await cmd.ExecuteScalarAsync())!;

            return new StoredBacktestRun(id, configId, name, config, result.Info.ConfigHash ?? DcaConfigSchema.ComputeHash(config), result.Info.EngineVersion,
                result.Info.DataFingerprint, runKey, result.Info.From, result.Info.To, result.Info.Settings, result.Metrics, score, scorerVersion, durationMs,
                Trim(now));
        });

        /// <summary>The full result (cycles, fills, equity curve) of a stored run.</summary>
        public Task<BacktestResult?> GetRunResultAsync(long id) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT DetailsGz FROM BacktestRuns WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            return await cmd.ExecuteScalarAsync() is byte[] details ? BacktestResultSerializer.FromGzip(details) : null;
        });

        /// <summary>Replaces a stored run's details - only for additions that don't change its result (the hold
        /// benchmark computed later for runs stored before it existed).</summary>
        public Task UpdateRunResultAsync(long id, BacktestResult result) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE BacktestRuns SET DetailsGz = $details WHERE Id = $id";
            cmd.Parameters.AddWithValue("$details", BacktestResultSerializer.ToGzip(result));
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
        });

        public Task RenameRunAsync(long id, string name) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE BacktestRuns SET Name = $name WHERE Id = $id";
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
        });

        public Task DeleteRunAsync(long id) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM BacktestRuns WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
        });

        // ============================================================================ mapping

        private const string RunColumns =
            "Id, ConfigId, Name, ConfigJson, ConfigHash, EngineVersion, DataFingerprint, RunKey, FromTime, ToTime, SettingsJson, MetricsJson, Score, ScorerVersion, DurationMs, CreatedAt";

        private static StoredBotConfig ReadConfig(SqliteDataReader reader)
            => new(reader.GetInt64(0), reader.GetString(1), DcaConfigSchema.Deserialize(reader.GetString(2)), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), FromUnix(reader.GetInt64(5)), FromUnix(reader.GetInt64(6)));

        private static StoredBacktestRun ReadRun(SqliteDataReader reader)
            => new(
                Id: reader.GetInt64(0),
                ConfigId: reader.IsDBNull(1) ? null : reader.GetInt64(1),
                Name: reader.GetString(2),
                Config: DcaConfigSchema.Deserialize(reader.GetString(3)),
                ConfigHash: reader.GetString(4),
                EngineVersion: reader.GetString(5),
                DataFingerprint: reader.GetString(6),
                RunKey: reader.GetString(7),
                From: FromUnix(reader.GetInt64(8)),
                To: FromUnix(reader.GetInt64(9)),
                Settings: BacktestResultSerializer.DeserializeSettings(reader.GetString(10)),
                Metrics: BacktestResultSerializer.DeserializeMetrics(reader.GetString(11)),
                Score: decimal.Parse(reader.GetString(12), CultureInfo.InvariantCulture),
                ScorerVersion: reader.GetString(13),
                DurationMs: reader.GetInt64(14),
                CreatedAt: FromUnix(reader.GetInt64(15)));

        private static void AddConfigParameters(SqliteCommand cmd, string name, DcaBotConfig config, string? note, DateTime now)
        {
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$exchange", config.Exchange);
            cmd.Parameters.AddWithValue("$symbol", config.Symbol);
            cmd.Parameters.AddWithValue("$direction", config.Direction.ToString());
            cmd.Parameters.AddWithValue("$json", DcaConfigSchema.ToCanonicalJson(config));
            cmd.Parameters.AddWithValue("$schema", config.SchemaVersion);
            cmd.Parameters.AddWithValue("$hash", DcaConfigSchema.ComputeHash(config));
            cmd.Parameters.AddWithValue("$note", (object?)note ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", ToUnix(now));
        }

        private static long ToUnix(DateTime value) => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToUnixTimeSeconds();

        private static DateTime FromUnix(long value) => DateTimeOffset.FromUnixTimeSeconds(value).UtcDateTime;

        private static DateTime Trim(DateTime value) => FromUnix(ToUnix(value));

        // ============================================================================ schema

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

                var versionCmd = connection.CreateCommand();
                versionCmd.CommandText = "PRAGMA user_version";
                var version = Convert.ToInt32(await versionCmd.ExecuteScalarAsync());
                if (version > CurrentSchemaVersion)
                {
                    throw new InvalidOperationException($"bots.db hat Schema-Version {version}, diese App-Version kennt höchstens {CurrentSchemaVersion}.");
                }

                // Migration steps, one per schema version - add "if (version < 7) { ... }" for the next change.
                if (version < 1)
                {
                    using var transaction = connection.BeginTransaction();
                    var create = connection.CreateCommand();
                    create.Transaction = transaction;
                    create.CommandText =
                        "CREATE TABLE IF NOT EXISTS BotConfigs (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Exchange TEXT NOT NULL, " +
                        "  Symbol TEXT NOT NULL, Direction TEXT NOT NULL, ConfigJson TEXT NOT NULL, SchemaVersion INTEGER NOT NULL, ConfigHash TEXT NOT NULL, " +
                        "  Note TEXT NULL, CreatedAt INTEGER NOT NULL, UpdatedAt INTEGER NOT NULL);" +
                        "CREATE TABLE IF NOT EXISTS BacktestRuns (Id INTEGER PRIMARY KEY AUTOINCREMENT, ConfigId INTEGER NULL, Name TEXT NOT NULL, " +
                        "  Exchange TEXT NOT NULL, Symbol TEXT NOT NULL, Direction TEXT NOT NULL, ConfigJson TEXT NOT NULL, SchemaVersion INTEGER NOT NULL, " +
                        "  ConfigHash TEXT NOT NULL, EngineVersion TEXT NOT NULL, DataFingerprint TEXT NOT NULL, RunKey TEXT NOT NULL, " +
                        "  FromTime INTEGER NOT NULL, ToTime INTEGER NOT NULL, Candles INTEGER NOT NULL, SettingsJson TEXT NOT NULL, RulesJson TEXT NOT NULL, " +
                        "  MetricsJson TEXT NOT NULL, Score TEXT NOT NULL, ScorerVersion TEXT NOT NULL, DetailsGz BLOB NOT NULL, DurationMs INTEGER NOT NULL, " +
                        "  CreatedAt INTEGER NOT NULL);" +
                        "CREATE INDEX IF NOT EXISTS IX_BacktestRuns_ConfigHash ON BacktestRuns (ConfigHash, DataFingerprint);" +
                        "CREATE UNIQUE INDEX IF NOT EXISTS IX_BacktestRuns_RunKey ON BacktestRuns (RunKey);" +
                        "PRAGMA user_version = 1;";
                    await create.ExecuteNonQueryAsync();
                    transaction.Commit();
                }

                if (version < 2)
                {
                    using var transaction = connection.BeginTransaction();
                    var create = connection.CreateCommand();
                    create.Transaction = transaction;
                    create.CommandText = OptimizationSchemaSql + "PRAGMA user_version = 2;";
                    await create.ExecuteNonQueryAsync();
                    transaction.Commit();
                }

                if (version < 3)
                {
                    using var transaction = connection.BeginTransaction();
                    var alter = connection.CreateCommand();
                    alter.Transaction = transaction;
                    alter.CommandText = OptimizationRobustnessSchemaSql + "PRAGMA user_version = 3;";
                    await alter.ExecuteNonQueryAsync();
                    transaction.Commit();
                }

                if (version < 4)
                {
                    using var transaction = connection.BeginTransaction();
                    var alter = connection.CreateCommand();
                    alter.Transaction = transaction;
                    alter.CommandText = OptimizationTemplateSchemaSql + "PRAGMA user_version = 4;";
                    await alter.ExecuteNonQueryAsync();
                    transaction.Commit();
                }

                // 5 (DCA-16): config schema v2 - saved configurations are rewritten as v2 and get their v2 hash, so "Speichern"
                // still recognises the loaded one. Runs and jobs keep the hashes they ran with (like after an engine change).
                if (version < 5)
                {
                    using var transaction = connection.BeginTransaction();
                    var read = connection.CreateCommand();
                    read.Transaction = transaction;
                    read.CommandText = "SELECT Id, ConfigJson FROM BotConfigs";
                    var rows = new List<(long Id, string Json)>();
                    using (var reader = await read.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            rows.Add((reader.GetInt64(0), reader.GetString(1)));
                        }
                    }

                    var update = connection.CreateCommand();
                    update.Transaction = transaction;
                    update.CommandText = "UPDATE BotConfigs SET ConfigJson = $json, SchemaVersion = $schema, ConfigHash = $hash WHERE Id = $id";
                    foreach (var (id, json) in rows)
                    {
                        var config = DcaConfigSchema.Deserialize(json);
                        update.Parameters.Clear();
                        update.Parameters.AddWithValue("$json", DcaConfigSchema.ToCanonicalJson(config));
                        update.Parameters.AddWithValue("$schema", config.SchemaVersion);
                        update.Parameters.AddWithValue("$hash", DcaConfigSchema.ComputeHash(config));
                        update.Parameters.AddWithValue("$id", id);
                        await update.ExecuteNonQueryAsync();
                    }

                    var bump = connection.CreateCommand();
                    bump.Transaction = transaction;
                    bump.CommandText = "PRAGMA user_version = 5;";
                    await bump.ExecuteNonQueryAsync();
                    transaction.Commit();
                }

                // 6 (DCA-19): the new columns, filled for the stored candidates from their configurations - old jobs can then be
                // filtered by variant too (they searched with the dynamics fixed as in the template).
                if (version < 6)
                {
                    using var transaction = connection.BeginTransaction();
                    var alter = connection.CreateCommand();
                    alter.Transaction = transaction;
                    alter.CommandText = OptimizationVariantSchemaSql;
                    await alter.ExecuteNonQueryAsync();

                    var read = connection.CreateCommand();
                    read.Transaction = transaction;
                    read.CommandText = "SELECT Id, ConfigJson FROM OptimizationCandidates WHERE ConfigJson LIKE '%\"dynamics\"%'";
                    var rows = new List<(long Id, string Variant, string Keys)>();
                    using (var reader = await read.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            var config = DcaConfigSchema.Deserialize(reader.GetString(1));
                            rows.Add((reader.GetInt64(0), DcaDynamics.Variant(config), DcaDynamics.ActiveKeys(config)));
                        }
                    }

                    var update = connection.CreateCommand();
                    update.Transaction = transaction;
                    update.CommandText = "UPDATE OptimizationCandidates SET Variant = $variant, Dynamics = $keys WHERE Id = $id";
                    foreach (var (id, variant, keys) in rows)
                    {
                        update.Parameters.Clear();
                        update.Parameters.AddWithValue("$variant", variant);
                        update.Parameters.AddWithValue("$keys", keys);
                        update.Parameters.AddWithValue("$id", id);
                        await update.ExecuteNonQueryAsync();
                    }

                    var bump = connection.CreateCommand();
                    bump.Transaction = transaction;
                    bump.CommandText = "PRAGMA user_version = 6;";
                    await bump.ExecuteNonQueryAsync();
                    transaction.Commit();
                }

                // A job that was running when the app ended can't go on - its stored evaluations stay.
                var interrupted = connection.CreateCommand();
                interrupted.CommandText = "UPDATE OptimizationJobs SET Status = $interrupted WHERE Status = $running";
                interrupted.Parameters.AddWithValue("$interrupted", nameof(OptimizationJobStatus.Interrupted));
                interrupted.Parameters.AddWithValue("$running", nameof(OptimizationJobStatus.Running));
                await interrupted.ExecuteNonQueryAsync();

                _initialized = true;
            }
            finally
            {
                _initLock.Release();
            }
        }
    }
}
