using System.Globalization;
using System.Text.Json;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Market;
using Microsoft.Data.Sqlite;

namespace CoinMonsterMaui.Net.Data
{
    /// <summary>Outcome of making a range available locally.</summary>
    /// <param name="From">Requested start (aligned to the interval).</param>
    /// <param name="To">Requested end, exclusive (aligned, never later than the last closed candle).</param>
    /// <param name="FirstAvailable">Earliest stored item in the range, null if there is none.</param>
    /// <param name="Count">Stored items in the range.</param>
    /// <param name="Notice">German hint, e.g. "Daten erst ab …" when the exchange has no older data.</param>
    public sealed record DataRangeResult(DateTime From, DateTime To, DateTime? FirstAvailable, int Count, string? Notice);

    public sealed record SymbolStorageInfo(string Exchange, string Symbol, int Candles, int FundingPoints, DateTime? FirstOpenTime,
        DateTime? LastOpenTime, long EstimatedBytes);

    /// <summary>
    /// Permanent local store of PERPETUAL market data for backtests (story DCA-2, ARCHITEKTUR §7.1): candles of any
    /// interval, funding history and symbol rules in their own SQLite file <c>backtest.db</c>.
    /// </summary>
    /// <remarks>
    /// <para>Deliberately separate from <see cref="CandleCache"/> (candles.db): that cache prunes 1m candles after two
    /// days and holds spot candles from the server, both unusable for a 30-365 day futures backtest. This store never
    /// prunes on its own - <see cref="DeleteSymbolAsync"/> is the user's "Daten verwalten" action.</para>
    /// <para>Unlike the other caches it is schema-versioned (PRAGMA user_version) so stage 3 can add tables
    /// (feature series, ...) by migration instead of a rebuild. Prices are stored as TEXT (invariant, normalized
    /// decimal), not REAL, so a backtest's data fingerprint is exactly reproducible.</para>
    /// <para>Gap filling is driven by a <c>Coverage</c> table of successfully fetched ranges, not by the presence of
    /// candles: a range the exchange answered with "no data" (before the listing, outages) counts as covered and is
    /// never requested again. Every request window is written in ONE transaction together with its coverage, so an
    /// aborted download leaves only complete windows and simply resumes with the rest.</para>
    /// <para>Same access pattern as the other caches: a new connection per call, all work inside Task.Run
    /// (Microsoft.Data.Sqlite's async methods are synchronous and would block the BlazorWebView's UI thread).</para>
    /// </remarks>
    public sealed class BacktestDataStore
    {
        public const int CurrentSchemaVersion = 2;

        private const string CandleKind = "Candles";
        private const string FundingKind = "Funding";
        private static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan FundingStep = TimeSpan.FromHours(1);

        /// <summary>Longest usual settlement interval - a first settlement later than this after the start means missing history.</summary>
        private static readonly TimeSpan MaxFundingInterval = TimeSpan.FromHours(8);
        private static readonly TimeSpan MetadataMaxAge = TimeSpan.FromHours(24);

        private readonly string _connectionString;
        private readonly IPerpMarketDataSource _source;
        private readonly TimeSpan _pauseBetweenRequests;
        private readonly SemaphoreSlim _initLock = new(1, 1);
        private readonly SemaphoreSlim _downloadLock = new(1, 1);
        private bool _initialized;

        /// <param name="dataPath">Folder for backtest.db (the app's DataPath).</param>
        /// <param name="pauseBetweenRequests">Courtesy pause between exchange requests (on top of the SDK's own rate
        /// limiting). Default 100 ms.</param>
        public BacktestDataStore(string dataPath, IPerpMarketDataSource source, TimeSpan? pauseBetweenRequests = null)
        {
            _connectionString = $"Data Source={Path.Combine(dataPath, "backtest.db")}";
            _source = source;
            _pauseBetweenRequests = pauseBetweenRequests ?? TimeSpan.FromMilliseconds(100);
        }

        // ============================================================================ candles

        /// <summary>
        /// Downloads whatever part of [from, to) is not covered yet, window by window. Ranges before the symbol's
        /// listing are detected once via daily candles and marked as covered-without-data instead of being requested
        /// minute by minute.
        /// </summary>
        public Task<DataRangeResult> EnsureRangeAsync(string exchange, string symbol, DateTime from, DateTime to,
            IProgress<DataLoadProgress>? progress = null, CancellationToken ct = default, TimeSpan? interval = null)
            => Task.Run(() => EnsureCandlesCoreAsync(exchange, symbol, from, to, interval ?? DefaultInterval, progress, ct), ct);

        /// <summary>The stored candles with open time in [from, to) as an immutable series.</summary>
        public Task<CandleSeries> LoadSeriesAsync(string exchange, string symbol, DateTime from, DateTime to, TimeSpan? interval = null,
            CancellationToken ct = default)
            => Task.Run(() => LoadSeriesCoreAsync(exchange, symbol, from, to, interval ?? DefaultInterval, ct), ct);

        /// <summary>Close of the newest stored 1m candle - a price to validate saved configurations against without
        /// asking the exchange (null when nothing of the symbol is stored).</summary>
        public Task<decimal?> GetLastCloseAsync(string exchange, string symbol) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Close FROM PerpCandles WHERE Exchange = $e AND Symbol = $s AND IntervalSec = 60 ORDER BY OpenTime DESC LIMIT 1";
            cmd.Parameters.AddWithValue("$e", exchange);
            cmd.Parameters.AddWithValue("$s", symbol);
            return await cmd.ExecuteScalarAsync() is string close ? decimal.Parse(close, CultureInfo.InvariantCulture) : (decimal?)null;
        });

        // ============================================================================ funding

        public Task<DataRangeResult> EnsureFundingRangeAsync(string exchange, string symbol, DateTime from, DateTime to,
            IProgress<DataLoadProgress>? progress = null, CancellationToken ct = default)
            => Task.Run(() => EnsureFundingCoreAsync(exchange, symbol, from, to, progress, ct), ct);

        public Task<IReadOnlyList<FundingPoint>> LoadFundingAsync(string exchange, string symbol, DateTime from, DateTime to, CancellationToken ct = default)
            => Task.Run(() => LoadFundingCoreAsync(exchange, symbol, from, to, ct), ct);

        // ============================================================================ symbols

        /// <summary>All USDT perpetuals of the exchange (cached 24 h, also on disk).</summary>
        public Task<IReadOnlyList<PerpSymbolInfo>> GetSymbolsAsync(string exchange, CancellationToken ct = default)
            => Task.Run(() => GetSymbolsCoreAsync(exchange, ct), ct);

        /// <summary>One symbol in full detail - trading rules incl. exchange extras and assumptions (cached 24 h).</summary>
        public Task<PerpSymbolInfo> GetSymbolInfoAsync(string exchange, string symbol, CancellationToken ct = default)
            => Task.Run(() => GetSymbolInfoCoreAsync(exchange, symbol, ct), ct);

        /// <summary>Watchlist id ("Bybit-BTC-USDT") → the exchange's perpetual, in full detail.</summary>
        /// <exception cref="MarketDataException">Not available as perpetual on that exchange.</exception>
        public async Task<PerpSymbolInfo> ResolveWatchlistSymbolAsync(string watchlistId, CancellationToken ct = default)
        {
            var (exchange, _, _) = PerpSymbolResolver.ParseWatchlistId(watchlistId);
            var resolved = PerpSymbolResolver.Resolve(watchlistId, await GetSymbolsAsync(exchange, ct));
            return await GetSymbolInfoAsync(exchange, resolved.Symbol, ct);
        }

        // ============================================================================ maintenance

        /// <summary>Removes all data of one symbol and gives the space back ("Daten verwalten").</summary>
        public Task DeleteSymbolAsync(string exchange, string symbol) => Task.Run(() => DeleteSymbolCoreAsync(exchange, symbol));

        public Task<IReadOnlyList<SymbolStorageInfo>> GetStorageInfoAsync() => Task.Run(GetStorageInfoCoreAsync);

        // ============================================================================ implementation: candles

        private async Task<DataRangeResult> EnsureCandlesCoreAsync(string exchange, string symbol, DateTime from, DateTime to, TimeSpan interval,
            IProgress<DataLoadProgress>? progress, CancellationToken ct)
        {
            var requested = AlignedRange(from, to, interval);
            if (!requested.IsEmpty)
            {
                await _downloadLock.WaitAsync(ct);
                try
                {
                    var intervalSec = (long)interval.TotalSeconds;
                    var missing = CoverageCalculator.Missing(requested, await GetCoverageAsync(exchange, symbol, CandleKind, intervalSec));

                    // Listing detection: when the very start of the range was never fetched, find the first day with
                    // data once (daily candles, a handful of requests) instead of walking empty minutes.
                    if (missing.Count > 0 && missing[0].From == requested.From)
                    {
                        progress?.Report(new DataLoadProgress("Listing-Suche", 0, 1));
                        // Only what lies a whole day before the first daily candle is surely empty: a daily candle can open
                        // before the range and still cover its start (Bitget's open at 16:00 UTC, midnight UTC+8 - seen
                        // live: 16 hours of every Bitget range were wrongly marked as "no data", "Daten erst ab … 16:00").
                        var firstDay = await FindFirstAvailableDayAsync(exchange, symbol, missing[0], ct);
                        var noDataUntil = firstDay == null ? missing[0].To : Max(requested.From, firstDay.Value - TimeSpan.FromDays(1));
                        if (noDataUntil > requested.From)
                        {
                            await AddCoverageAsync(exchange, symbol, CandleKind, intervalSec, new TimeRange(requested.From, noDataUntil));
                            missing = CoverageCalculator.Missing(requested, await GetCoverageAsync(exchange, symbol, CandleKind, intervalSec));
                        }
                    }

                    var pageSize = _source.GetKlinePageSize(exchange);
                    var windows = missing.SelectMany(range => CoverageCalculator.SplitIntoWindows(range, interval, pageSize)).ToList();
                    for (var i = 0; i < windows.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report(new DataLoadProgress("Kursdaten", i, windows.Count));
                        var candles = await _source.GetKlinesAsync(exchange, symbol, interval, windows[i].From, windows[i].To, ct);
                        await StoreCandlesAsync(exchange, symbol, intervalSec, windows[i], candles);
                        if (i < windows.Count - 1)
                        {
                            await Task.Delay(_pauseBetweenRequests, ct);
                        }
                    }

                    progress?.Report(new DataLoadProgress("Kursdaten", windows.Count, windows.Count));
                }
                finally
                {
                    await CompactCoverageAsync(exchange, symbol, CandleKind, (long)interval.TotalSeconds);
                    _downloadLock.Release();
                }
            }

            var (count, first) = await CountAsync("SELECT COUNT(*), MIN(OpenTime) FROM PerpCandles " +
                                                  "WHERE Exchange = $exchange AND Symbol = $symbol AND IntervalSec = $interval AND OpenTime >= $from AND OpenTime < $to",
                exchange, symbol, (long)interval.TotalSeconds, requested);
            return new DataRangeResult(requested.From, requested.To, first, count, LateStartNotice(requested, first, interval, count));
        }

        private async Task<DateTime?> FindFirstAvailableDayAsync(string exchange, string symbol, TimeRange range, CancellationToken ct)
        {
            var day = TimeSpan.FromDays(1);
            var search = new TimeRange(CoverageCalculator.Floor(range.From, day), range.To);
            foreach (var window in CoverageCalculator.SplitIntoWindows(search, day, _source.GetKlinePageSize(exchange)))
            {
                var days = await _source.GetKlinesAsync(exchange, symbol, day, window.From, window.To, ct);
                if (days.Count > 0)
                {
                    return days[0].OpenTime;
                }

                await Task.Delay(_pauseBetweenRequests, ct);
            }

            return null;
        }

        private async Task StoreCandlesAsync(string exchange, string symbol, long intervalSec, TimeRange window, IReadOnlyList<Candle> candles)
        {
            using var connection = await OpenConnectionAsync();
            using var transaction = connection.BeginTransaction();

            var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT OR REPLACE INTO PerpCandles (Exchange, Symbol, IntervalSec, OpenTime, Open, High, Low, Close, Volume) " +
                                 "VALUES ($exchange, $symbol, $interval, $time, $open, $high, $low, $close, $volume)";
            var pExchange = insert.Parameters.Add("$exchange", SqliteType.Text);
            var pSymbol = insert.Parameters.Add("$symbol", SqliteType.Text);
            var pInterval = insert.Parameters.Add("$interval", SqliteType.Integer);
            var pTime = insert.Parameters.Add("$time", SqliteType.Integer);
            var pOpen = insert.Parameters.Add("$open", SqliteType.Text);
            var pHigh = insert.Parameters.Add("$high", SqliteType.Text);
            var pLow = insert.Parameters.Add("$low", SqliteType.Text);
            var pClose = insert.Parameters.Add("$close", SqliteType.Text);
            var pVolume = insert.Parameters.Add("$volume", SqliteType.Text);
            pExchange.Value = exchange;
            pSymbol.Value = symbol;
            pInterval.Value = intervalSec;
            foreach (var candle in candles)
            {
                pTime.Value = ToUnixSeconds(candle.OpenTime);
                pOpen.Value = DecimalText.Format(candle.Open);
                pHigh.Value = DecimalText.Format(candle.High);
                pLow.Value = DecimalText.Format(candle.Low);
                pClose.Value = DecimalText.Format(candle.Close);
                pVolume.Value = DecimalText.Format(candle.Volume);
                await insert.ExecuteNonQueryAsync();
            }

            await InsertCoverageAsync(connection, transaction, exchange, symbol, CandleKind, intervalSec, window);
            transaction.Commit();
        }

        private async Task<CandleSeries> LoadSeriesCoreAsync(string exchange, string symbol, DateTime from, DateTime to, TimeSpan interval, CancellationToken ct)
        {
            var range = AlignedRange(from, to, interval, clampToNow: false);
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT OpenTime, Open, High, Low, Close, Volume FROM PerpCandles " +
                              "WHERE Exchange = $exchange AND Symbol = $symbol AND IntervalSec = $interval AND OpenTime >= $from AND OpenTime < $to " +
                              "ORDER BY OpenTime";
            cmd.Parameters.AddWithValue("$exchange", exchange);
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$interval", (long)interval.TotalSeconds);
            cmd.Parameters.AddWithValue("$from", ToUnixSeconds(range.From));
            cmd.Parameters.AddWithValue("$to", ToUnixSeconds(range.To));

            var candles = new List<Candle>();
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                candles.Add(new Candle(FromUnixSeconds(reader.GetInt64(0)), Parse(reader.GetString(1)), Parse(reader.GetString(2)),
                    Parse(reader.GetString(3)), Parse(reader.GetString(4)), Parse(reader.GetString(5))));
            }

            return CandleSeries.Create(candles, interval);
        }

        // ============================================================================ implementation: funding

        private async Task<DataRangeResult> EnsureFundingCoreAsync(string exchange, string symbol, DateTime from, DateTime to,
            IProgress<DataLoadProgress>? progress, CancellationToken ct)
        {
            var requested = AlignedRange(from, to, FundingStep);
            if (!requested.IsEmpty)
            {
                await _downloadLock.WaitAsync(ct);
                try
                {
                    var missing = CoverageCalculator.Missing(requested, await GetCoverageAsync(exchange, symbol, FundingKind, 0));
                    var pageSize = _source.GetFundingPageSize(exchange);
                    var windows = missing.SelectMany(range => CoverageCalculator.SplitIntoWindows(range, FundingStep, pageSize)).ToList();
                    for (var i = 0; i < windows.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report(new DataLoadProgress("Funding", i, windows.Count));
                        var points = await _source.GetFundingHistoryAsync(exchange, symbol, windows[i].From, windows[i].To, ct);
                        await StoreFundingAsync(exchange, symbol, windows[i], points);
                        if (i < windows.Count - 1)
                        {
                            await Task.Delay(_pauseBetweenRequests, ct);
                        }
                    }

                    progress?.Report(new DataLoadProgress("Funding", windows.Count, windows.Count));
                }
                finally
                {
                    await CompactCoverageAsync(exchange, symbol, FundingKind, 0);
                    _downloadLock.Release();
                }
            }

            var (count, first) = await CountAsync("SELECT COUNT(*), MIN(Time) FROM FundingRates " +
                                                  "WHERE Exchange = $exchange AND Symbol = $symbol AND Time >= $from AND Time < $to",
                exchange, symbol, intervalSec: null, requested);
            // No funding at all the run reports itself ("Funding nicht verfügbar …"); a history starting only inside the
            // period would go unnoticed otherwise (story DCA-2 AK 4).
            var notice = count > 0 && first is { } start && start - requested.From > MaxFundingInterval
                ? string.Create(CultureInfo.GetCultureInfo("de-CH"), $"Funding-Historie erst ab {start:dd.MM.yyyy HH:mm} UTC – davor ohne Funding simuliert.")
                : null;
            return new DataRangeResult(requested.From, requested.To, first, count, notice);
        }

        private async Task StoreFundingAsync(string exchange, string symbol, TimeRange window, IReadOnlyList<FundingPoint> points)
        {
            using var connection = await OpenConnectionAsync();
            using var transaction = connection.BeginTransaction();
            var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT OR REPLACE INTO FundingRates (Exchange, Symbol, Time, Rate) VALUES ($exchange, $symbol, $time, $rate)";
            insert.Parameters.AddWithValue("$exchange", exchange);
            insert.Parameters.AddWithValue("$symbol", symbol);
            var pTime = insert.Parameters.Add("$time", SqliteType.Integer);
            var pRate = insert.Parameters.Add("$rate", SqliteType.Text);
            foreach (var point in points)
            {
                pTime.Value = ToUnixSeconds(point.Time);
                pRate.Value = DecimalText.Format(point.Rate);
                await insert.ExecuteNonQueryAsync();
            }

            await InsertCoverageAsync(connection, transaction, exchange, symbol, FundingKind, 0, window);
            transaction.Commit();
        }

        private async Task<IReadOnlyList<FundingPoint>> LoadFundingCoreAsync(string exchange, string symbol, DateTime from, DateTime to, CancellationToken ct)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Time, Rate FROM FundingRates WHERE Exchange = $exchange AND Symbol = $symbol AND Time >= $from AND Time < $to ORDER BY Time";
            cmd.Parameters.AddWithValue("$exchange", exchange);
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$from", ToUnixSeconds(from));
            cmd.Parameters.AddWithValue("$to", ToUnixSeconds(to));

            var points = new List<FundingPoint>();
            using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                points.Add(new FundingPoint(FromUnixSeconds(reader.GetInt64(0)), Parse(reader.GetString(1))));
            }

            return points;
        }

        // ============================================================================ implementation: symbols

        private async Task<IReadOnlyList<PerpSymbolInfo>> GetSymbolsCoreAsync(string exchange, CancellationToken ct)
        {
            var cached = await ReadJsonAsync<List<PerpSymbolInfo>>("SELECT Json, FetchedAt FROM SymbolLists WHERE Exchange = $exchange", exchange, null);
            if (cached is { } fresh)
            {
                return fresh;
            }

            var symbols = await _source.GetSymbolsAsync(exchange, ct);
            await WriteJsonAsync("INSERT OR REPLACE INTO SymbolLists (Exchange, Json, FetchedAt) VALUES ($exchange, $json, $fetchedAt)", exchange, null, symbols);
            return symbols;
        }

        private async Task<PerpSymbolInfo> GetSymbolInfoCoreAsync(string exchange, string symbol, CancellationToken ct)
        {
            var cached = await ReadJsonAsync<PerpSymbolInfo>("SELECT Json, FetchedAt FROM SymbolRules WHERE Exchange = $exchange AND Symbol = $symbol", exchange, symbol);
            if (cached != null)
            {
                return cached;
            }

            var info = await _source.GetSymbolAsync(exchange, symbol, ct);
            await WriteJsonAsync("INSERT OR REPLACE INTO SymbolRules (Exchange, Symbol, Json, FetchedAt) VALUES ($exchange, $symbol, $json, $fetchedAt)",
                exchange, symbol, info);
            return info;
        }

        private async Task<T?> ReadJsonAsync<T>(string sql, string exchange, string? symbol) where T : class
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$exchange", exchange);
            if (symbol != null)
            {
                cmd.Parameters.AddWithValue("$symbol", symbol);
            }

            using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync() || DateTime.UtcNow - FromUnixSeconds(reader.GetInt64(1)) > MetadataMaxAge)
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<T>(reader.GetString(0));
            }
            catch (JsonException)
            {
                return null; // stale shape from an older version - refetch
            }
        }

        private async Task WriteJsonAsync<T>(string sql, string exchange, string? symbol, T value)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$exchange", exchange);
            if (symbol != null)
            {
                cmd.Parameters.AddWithValue("$symbol", symbol);
            }

            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(value));
            cmd.Parameters.AddWithValue("$fetchedAt", ToUnixSeconds(DateTime.UtcNow));
            await cmd.ExecuteNonQueryAsync();
        }

        // ============================================================================ implementation: maintenance

        private async Task DeleteSymbolCoreAsync(string exchange, string symbol)
        {
            using (var connection = await OpenConnectionAsync())
            using (var transaction = connection.BeginTransaction())
            {
                foreach (var table in new[] { "PerpCandles", "FundingRates", "Coverage", "SymbolRules" })
                {
                    var cmd = connection.CreateCommand();
                    cmd.Transaction = transaction;
                    cmd.CommandText = $"DELETE FROM {table} WHERE Exchange = $exchange AND Symbol = $symbol";
                    cmd.Parameters.AddWithValue("$exchange", exchange);
                    cmd.Parameters.AddWithValue("$symbol", symbol);
                    await cmd.ExecuteNonQueryAsync();
                }

                transaction.Commit();
            }

            using var vacuumConnection = await OpenConnectionAsync();
            var vacuum = vacuumConnection.CreateCommand();
            vacuum.CommandText = "VACUUM";
            await vacuum.ExecuteNonQueryAsync();
        }

        private async Task<IReadOnlyList<SymbolStorageInfo>> GetStorageInfoCoreAsync()
        {
            using var connection = await OpenConnectionAsync();

            long databaseBytes;
            var size = connection.CreateCommand();
            size.CommandText = "SELECT page_count * page_size FROM pragma_page_count(), pragma_page_size()";
            databaseBytes = Convert.ToInt64(await size.ExecuteScalarAsync() ?? 0L);

            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT c.Exchange, c.Symbol, c.Candles, c.FirstTime, c.LastTime, " +
                              "(SELECT COUNT(*) FROM FundingRates f WHERE f.Exchange = c.Exchange AND f.Symbol = c.Symbol) " +
                              "FROM (SELECT Exchange, Symbol, COUNT(*) AS Candles, MIN(OpenTime) AS FirstTime, MAX(OpenTime) AS LastTime " +
                              "      FROM PerpCandles GROUP BY Exchange, Symbol) c ORDER BY c.Exchange, c.Symbol";
            var rows = new List<(string Exchange, string Symbol, int Candles, long First, long Last, int Funding)>();
            using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt64(3), reader.GetInt64(4), reader.GetInt32(5)));
                }
            }

            // No per-table size accounting in plain SQLite builds - distribute the file size by row count.
            var totalRows = Math.Max(1, rows.Sum(r => (long)r.Candles + r.Funding));
            return rows.Select(r => new SymbolStorageInfo(r.Exchange, r.Symbol, r.Candles, r.Funding, FromUnixSeconds(r.First), FromUnixSeconds(r.Last),
                databaseBytes * (r.Candles + r.Funding) / totalRows)).ToList();
        }

        // ============================================================================ coverage

        private async Task<IReadOnlyList<TimeRange>> GetCoverageAsync(string exchange, string symbol, string kind, long intervalSec)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT FromTime, ToTime FROM Coverage WHERE Exchange = $exchange AND Symbol = $symbol AND Kind = $kind AND IntervalSec = $interval";
            cmd.Parameters.AddWithValue("$exchange", exchange);
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$kind", kind);
            cmd.Parameters.AddWithValue("$interval", intervalSec);

            var ranges = new List<TimeRange>();
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                ranges.Add(new TimeRange(FromUnixSeconds(reader.GetInt64(0)), FromUnixSeconds(reader.GetInt64(1))));
            }

            return ranges;
        }

        private async Task AddCoverageAsync(string exchange, string symbol, string kind, long intervalSec, TimeRange range)
        {
            using var connection = await OpenConnectionAsync();
            using var transaction = connection.BeginTransaction();
            await InsertCoverageAsync(connection, transaction, exchange, symbol, kind, intervalSec, range);
            transaction.Commit();
        }

        private static async Task InsertCoverageAsync(SqliteConnection connection, SqliteTransaction transaction, string exchange, string symbol,
            string kind, long intervalSec, TimeRange range)
        {
            var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "INSERT INTO Coverage (Exchange, Symbol, Kind, IntervalSec, FromTime, ToTime) VALUES ($exchange, $symbol, $kind, $interval, $from, $to)";
            cmd.Parameters.AddWithValue("$exchange", exchange);
            cmd.Parameters.AddWithValue("$symbol", symbol);
            cmd.Parameters.AddWithValue("$kind", kind);
            cmd.Parameters.AddWithValue("$interval", intervalSec);
            cmd.Parameters.AddWithValue("$from", ToUnixSeconds(range.From));
            cmd.Parameters.AddWithValue("$to", ToUnixSeconds(range.To));
            await cmd.ExecuteNonQueryAsync();
        }

        /// <summary>One row per window would grow without bound - replace them by their merged ranges.</summary>
        private async Task CompactCoverageAsync(string exchange, string symbol, string kind, long intervalSec)
        {
            var merged = CoverageCalculator.Merge(await GetCoverageAsync(exchange, symbol, kind, intervalSec));
            using var connection = await OpenConnectionAsync();
            using var transaction = connection.BeginTransaction();
            var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM Coverage WHERE Exchange = $exchange AND Symbol = $symbol AND Kind = $kind AND IntervalSec = $interval";
            delete.Parameters.AddWithValue("$exchange", exchange);
            delete.Parameters.AddWithValue("$symbol", symbol);
            delete.Parameters.AddWithValue("$kind", kind);
            delete.Parameters.AddWithValue("$interval", intervalSec);
            await delete.ExecuteNonQueryAsync();
            foreach (var range in merged)
            {
                await InsertCoverageAsync(connection, transaction, exchange, symbol, kind, intervalSec, range);
            }

            transaction.Commit();
        }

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
                    throw new InvalidOperationException(
                        $"backtest.db hat Schema-Version {version}, diese App-Version kennt höchstens {CurrentSchemaVersion}.");
                }

                // Migration steps, one per schema version - add "if (version < 3) { ... }" for the next change.
                if (version < 1)
                {
                    using var transaction = connection.BeginTransaction();
                    var create = connection.CreateCommand();
                    create.Transaction = transaction;
                    create.CommandText =
                        "CREATE TABLE IF NOT EXISTS PerpCandles (Exchange TEXT NOT NULL, Symbol TEXT NOT NULL, IntervalSec INTEGER NOT NULL, OpenTime INTEGER NOT NULL, " +
                        "  Open TEXT NOT NULL, High TEXT NOT NULL, Low TEXT NOT NULL, Close TEXT NOT NULL, Volume TEXT NOT NULL, " +
                        "  PRIMARY KEY (Exchange, Symbol, IntervalSec, OpenTime)) WITHOUT ROWID;" +
                        "CREATE TABLE IF NOT EXISTS FundingRates (Exchange TEXT NOT NULL, Symbol TEXT NOT NULL, Time INTEGER NOT NULL, Rate TEXT NOT NULL, " +
                        "  PRIMARY KEY (Exchange, Symbol, Time)) WITHOUT ROWID;" +
                        "CREATE TABLE IF NOT EXISTS Coverage (Exchange TEXT NOT NULL, Symbol TEXT NOT NULL, Kind TEXT NOT NULL, IntervalSec INTEGER NOT NULL, " +
                        "  FromTime INTEGER NOT NULL, ToTime INTEGER NOT NULL);" +
                        "CREATE INDEX IF NOT EXISTS IX_Coverage_Key ON Coverage (Exchange, Symbol, Kind, IntervalSec);" +
                        "CREATE TABLE IF NOT EXISTS SymbolLists (Exchange TEXT NOT NULL PRIMARY KEY, Json TEXT NOT NULL, FetchedAt INTEGER NOT NULL);" +
                        "CREATE TABLE IF NOT EXISTS SymbolRules (Exchange TEXT NOT NULL, Symbol TEXT NOT NULL, Json TEXT NOT NULL, FetchedAt INTEGER NOT NULL, " +
                        "  PRIMARY KEY (Exchange, Symbol));" +
                        "PRAGMA user_version = 1;";
                    await create.ExecuteNonQueryAsync();
                    transaction.Commit();
                }

                // 2: Ranges were recorded as covered although data was missing - Bitget candles (no history beyond ~31
                // days, first candle of every window lost) and funding (only the newest page), and the start of ranges
                // on exchanges whose daily candles don't open at 00:00 UTC (listing detection). Forgetting the coverage
                // makes the next request fetch again; the stored candles and funding rates stay.
                if (version < 2)
                {
                    using var transaction = connection.BeginTransaction();
                    var migrate = connection.CreateCommand();
                    migrate.Transaction = transaction;
                    migrate.CommandText = "DELETE FROM Coverage; PRAGMA user_version = 2;";
                    await migrate.ExecuteNonQueryAsync();
                    transaction.Commit();
                }

                _initialized = true;
            }
            finally
            {
                _initLock.Release();
            }
        }

        // ============================================================================ helpers

        private async Task<(int Count, DateTime? First)> CountAsync(string sql, string exchange, string symbol, long? intervalSec, TimeRange range)
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$exchange", exchange);
            cmd.Parameters.AddWithValue("$symbol", symbol);
            if (intervalSec is { } interval)
            {
                cmd.Parameters.AddWithValue("$interval", interval);
            }

            cmd.Parameters.AddWithValue("$from", ToUnixSeconds(range.From));
            cmd.Parameters.AddWithValue("$to", ToUnixSeconds(range.To));
            using var reader = await cmd.ExecuteReaderAsync();
            await reader.ReadAsync();
            return (reader.GetInt32(0), reader.IsDBNull(1) ? null : FromUnixSeconds(reader.GetInt64(1)));
        }

        /// <summary>Aligned to the interval; the end never beyond the last CLOSED candle (the running one would be
        /// stored half-finished).</summary>
        private static TimeRange AlignedRange(DateTime from, DateTime to, TimeSpan interval, bool clampToNow = true)
        {
            var alignedFrom = CoverageCalculator.Floor(from, interval);
            var alignedTo = CoverageCalculator.Floor(to, interval);
            if (clampToNow)
            {
                var lastClosedEnd = CoverageCalculator.Floor(DateTime.UtcNow, interval);
                alignedTo = alignedTo < lastClosedEnd ? alignedTo : lastClosedEnd;
            }

            return new TimeRange(alignedFrom, alignedTo);
        }

        private static string? LateStartNotice(TimeRange requested, DateTime? first, TimeSpan interval, int count)
        {
            if (count == 0)
            {
                return "Für diesen Zeitraum liefert die Börse keine Kursdaten.";
            }

            return first is { } start && start - requested.From > interval
                ? string.Create(CultureInfo.GetCultureInfo("de-CH"), $"Daten erst ab {start:dd.MM.yyyy HH:mm} UTC verfügbar.")
                : null;
        }

        private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

        private static decimal Parse(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

        private static long ToUnixSeconds(DateTime time) => new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)).ToUnixTimeSeconds();

        private static DateTime FromUnixSeconds(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
    }
}
