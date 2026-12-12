using System.Collections.Concurrent;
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
    /// <para>Backtest candles come only from an exchange's zip archive (decided 2026-10-26, ARCHITEKTUR §12.1a), stored
    /// under <see cref="ArchiveKey"/> - apart from the REST candles the bot chart loads under the exchange's own name,
    /// so the two never mix in one series.</para>
    /// </remarks>
    public sealed class BacktestDataStore
    {
        public const int CurrentSchemaVersion = 3;

        private const string CandleKind = "Candles";
        private const string FundingKind = "Funding";

        /// <summary>Funding of a not yet archived month, fetched via REST - replaced once the month's file appears.</summary>
        private const string FundingRestKind = "FundingRest";
        private static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan FundingStep = TimeSpan.FromHours(1);

        /// <summary>Longest usual settlement interval - a first settlement later than this after the start means missing history.</summary>
        private static readonly TimeSpan MaxFundingInterval = TimeSpan.FromHours(8);
        private static readonly TimeSpan MetadataMaxAge = TimeSpan.FromHours(24);

        /// <summary>The newest daily file appears once a day (~08:30 UTC) - its end is asked again after this.</summary>
        private static readonly TimeSpan ArchiveEndMaxAge = TimeSpan.FromMinutes(30);

        /// <summary>Archive files downloaded at the same time: every request waits ~0.7 s for its first byte (measured
        /// 2026-10-26), one after the other a year took 80 s.</summary>
        private const int ArchiveDownloadsInParallel = 6;

        private readonly string _connectionString;
        private readonly IPerpMarketDataSource _source;
        private readonly IPerpArchiveSource? _archive;
        private readonly TimeSpan _pauseBetweenRequests;
        private readonly SemaphoreSlim _initLock = new(1, 1);
        private readonly SemaphoreSlim _downloadLock = new(1, 1);
        private readonly ConcurrentDictionary<string, (DateTime CheckedAt, DateTime? End)> _archiveEnds = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>A symbol's first archive file - doesn't change, so searched once per app run.</summary>
        private readonly ConcurrentDictionary<string, ArchiveFile?> _archiveStarts = new(StringComparer.OrdinalIgnoreCase);
        private bool _initialized;

        /// <param name="dataPath">Folder for backtest.db (the app's DataPath).</param>
        /// <param name="archive">Zip archive for backtest candles (Binance); null = no archive (tests).</param>
        /// <param name="pauseBetweenRequests">Courtesy pause between exchange requests (on top of the SDK's own rate
        /// limiting). Default 100 ms.</param>
        public BacktestDataStore(string dataPath, IPerpMarketDataSource source, IPerpArchiveSource? archive = null, TimeSpan? pauseBetweenRequests = null)
        {
            _connectionString = $"Data Source={Path.Combine(dataPath, "backtest.db")}";
            _source = source;
            _archive = archive;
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

        // ============================================================================ archive (backtest candles)

        /// <summary>Store key of an exchange's archive data ("Binance-Archiv") for <see cref="LoadSeriesAsync"/> and
        /// <see cref="LoadFundingAsync"/>; also how it appears in "Daten verwalten".</summary>
        public static string ArchiveKey(string exchange) => $"{exchange}-Archiv";

        /// <summary>Store key of the archive's mark price candles ("Binance-Archiv-Mark", D3) - own coverage, never mixed
        /// with the last price candles; "Daten verwalten" shows it as its own row.</summary>
        public static string ArchiveMarkKey(string exchange) => $"{exchange}-Archiv-Mark";

        /// <summary>The exchange behind an <see cref="ArchiveKey"/> ("Binance-Archiv" → "Binance"), null for any other key.</summary>
        public static string? ArchiveExchangeOf(string storeKey)
            => storeKey.EndsWith("-Archiv", StringComparison.Ordinal) ? storeKey[..^"-Archiv".Length] : null;

        /// <summary>The exchange whose archive supplies ALL backtest candles (D2: Binance), null without archive.</summary>
        public string? ArchiveExchange => _archive?.SupportedExchanges.FirstOrDefault();

        /// <summary>Whether backtest candles of this exchange can come from its zip archive.</summary>
        public bool HasArchive(string exchange)
            => _archive != null && _archive.SupportedExchanges.Contains(exchange, StringComparer.OrdinalIgnoreCase);

        /// <summary>Exclusive end of the archive's published data - the end of its newest daily file, usually today
        /// 00:00 UTC (yesterday's file appears ~08:30 UTC); null when the symbol has no archive. Cached for 30 min.</summary>
        public Task<DateTime?> GetArchiveEndAsync(string exchange, string symbol, CancellationToken ct = default)
            => Task.Run(() => GetArchiveEndCoreAsync(exchange, symbol, ct), ct);

        /// <summary>
        /// Makes the 1m candles of [from, to) available from the zip archive: whole months from monthly files, the
        /// running month from daily files; the end is cut to <see cref="GetArchiveEndAsync"/>. Before the symbol's first
        /// file the range is marked as covered without data ("Daten erst ab …").
        /// </summary>
        /// <param name="price">Last price candles under <see cref="ArchiveKey"/>, or mark price candles (D3) under
        /// <see cref="ArchiveMarkKey"/> - same files layout, same time bounds.</param>
        /// <param name="interval">1m (backtests) or 1h (DCA-20: an anchored VWAP's whole history - ~720 candles per monthly
        /// file instead of ~43 000); stored next to each other, told apart by the interval.</param>
        /// <exception cref="MarketDataException">The symbol has no archive, or a file is damaged.</exception>
        public Task<DataRangeResult> EnsureArchiveRangeAsync(string exchange, string symbol, DateTime from, DateTime to,
            IProgress<DataLoadProgress>? progress = null, CancellationToken ct = default, ArchivePrice price = ArchivePrice.Last,
            ArchiveInterval interval = ArchiveInterval.OneMinute)
            => Task.Run(() => EnsureArchiveCandlesCoreAsync(exchange, symbol, from, to, price, interval, progress, ct), ct);

        /// <summary>Funding for archive backtests: whole past months from the archive's monthly files, the rest (there
        /// are no daily funding files) from the exchange's REST history until the month's file appears.</summary>
        public Task<DataRangeResult> EnsureArchiveFundingRangeAsync(string exchange, string symbol, DateTime from, DateTime to,
            IProgress<DataLoadProgress>? progress = null, CancellationToken ct = default)
            => Task.Run(() => EnsureArchiveFundingCoreAsync(exchange, symbol, from, to, progress, ct), ct);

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

            // Sized up front: five years of 1m are 2.6 million candles (~230 MB) - a growing list would copy them
            // several times on top of the series' own arrays (seen live: 1 GB peak).
            var (expected, _) = await CountAsync("SELECT COUNT(*), MIN(OpenTime) FROM PerpCandles " +
                                                 "WHERE Exchange = $exchange AND Symbol = $symbol AND IntervalSec = $interval AND OpenTime >= $from AND OpenTime < $to",
                exchange, symbol, (long)interval.TotalSeconds, range);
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

            var candles = new List<Candle>(expected);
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

        private async Task StoreFundingAsync(string exchange, string symbol, TimeRange window, IReadOnlyList<FundingPoint> points, string kind = FundingKind)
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

            await InsertCoverageAsync(connection, transaction, exchange, symbol, kind, 0, window);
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

        // ============================================================================ implementation: archive

        private IPerpArchiveSource RequireArchive(string exchange) => HasArchive(exchange)
            ? _archive!
            : throw new MarketDataException($"Für {exchange} gibt es kein Kursarchiv – Backtest-Kerzen kommen aus dem Binance-Archiv.");

        private async Task<DateTime?> GetArchiveEndCoreAsync(string exchange, string symbol, CancellationToken ct)
        {
            var archive = RequireArchive(exchange);
            var key = $"{exchange}|{symbol}";
            if (_archiveEnds.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.CheckedAt < ArchiveEndMaxAge)
            {
                return cached.End;
            }

            var end = await ArchivePlanner.FindEndAsync(file => archive.ExistsAsync(exchange, symbol, file, ct: ct), DateTime.UtcNow);
            _archiveEnds[key] = (DateTime.UtcNow, end);
            return end;
        }

        private async Task<DataRangeResult> EnsureArchiveCandlesCoreAsync(string exchange, string symbol, DateTime from, DateTime to, ArchivePrice price,
            ArchiveInterval interval, IProgress<DataLoadProgress>? progress, CancellationToken ct)
        {
            var archive = RequireArchive(exchange);
            var end = await GetArchiveEndCoreAsync(exchange, symbol, ct)
                      ?? throw new MarketDataException($"Für {symbol} gibt es keine Dateien im {exchange}-Archiv – kein Backtest möglich.");
            var key = price == ArchivePrice.Mark ? ArchiveMarkKey(exchange) : ArchiveKey(exchange);
            var stage = (price == ArchivePrice.Mark ? $"{exchange}-Mark-Preis" : $"{exchange}-Archiv") + (interval == ArchiveInterval.OneHour ? " (1h)" : string.Empty);
            var span = interval.Duration();
            var intervalSec = (long)span.TotalSeconds;
            var requested = AlignedRange(from, to < end ? to : end, span, clampToNow: false);
            if (!requested.IsEmpty)
            {
                await _downloadLock.WaitAsync(ct);
                try
                {
                    var missing = CoverageCalculator.Missing(requested, await GetCoverageAsync(key, symbol, CandleKind, intervalSec));

                    // Listing detection, as for REST: when the start of the range was never fetched, find the symbol's
                    // first file once instead of asking for every month before it.
                    if (missing.Count > 0 && missing[0].From == requested.From)
                    {
                        progress?.Report(new DataLoadProgress("Listing-Suche", 0, 1));
                        var startKey = $"{exchange}|{symbol}|{price}|{interval}";
                        if (!_archiveStarts.TryGetValue(startKey, out var firstFile))
                        {
                            firstFile = await ArchivePlanner.FindFirstAsync(file => archive.ExistsAsync(exchange, symbol, file, price, ct, interval),
                                archive.GetArchiveStart(exchange), end);
                            _archiveStarts[startKey] = firstFile;
                        }

                        var noDataUntil = firstFile?.Start ?? requested.To;
                        if (noDataUntil > requested.From)
                        {
                            await AddCoverageAsync(key, symbol, CandleKind, intervalSec,
                                new TimeRange(requested.From, noDataUntil < requested.To ? noDataUntil : requested.To));
                            missing = CoverageCalculator.Missing(requested, await GetCoverageAsync(key, symbol, CandleKind, intervalSec));
                        }
                    }

                    var files = ArchivePlanner.PlanFiles(missing, ArchiveFile.Month(DateTime.UtcNow).Start).ToList();
                    using var downloads = new ArchivePrefetch<IReadOnlyList<Candle>?>(file => archive.GetCandlesAsync(exchange, symbol, file, price, ct, interval));
                    for (var i = 0; i < files.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report(new DataLoadProgress(stage, i, files.Count));
                        var file = files[i];
                        var candles = await downloads.TakeAsync(files, i);
                        if (candles == null)
                        {
                            // A month's file appears ~2 days after the month - until then its daily files. A missing
                            // daily file stays uncovered (asked again next time) and shows up as a data gap.
                            if (file.Kind == ArchiveFileKind.Month)
                            {
                                var days = ArchivePlanner.DaysOf(new TimeRange(file.Start, file.End < end ? file.End : end))
                                    .Where(day => missing.Any(range => range.From < day.End && day.Start < range.To));
                                files.InsertRange(i + 1, days);
                            }

                            continue;
                        }

                        await StoreCandlesAsync(key, symbol, intervalSec, file.Range, candles);
                        if (file.Kind == ArchiveFileKind.Month)
                        {
                            // An incomplete monthly file: its missing days come from their daily files.
                            files.InsertRange(i + 1, ArchivePlanner.MissingDays(file, candles, end).Where(day => !files.Contains(day)));
                        }
                    }

                    progress?.Report(new DataLoadProgress(stage, files.Count, files.Count));
                }
                finally
                {
                    await CompactCoverageAsync(key, symbol, CandleKind, intervalSec);
                    _downloadLock.Release();
                }
            }

            var (count, first) = await CountAsync("SELECT COUNT(*), MIN(OpenTime) FROM PerpCandles " +
                                                  "WHERE Exchange = $exchange AND Symbol = $symbol AND IntervalSec = $interval AND OpenTime >= $from AND OpenTime < $to",
                key, symbol, intervalSec, requested);
            var notice = LateStartNotice(requested, first, span, count);
            if (CoverageCalculator.Floor(to, span) > end)
            {
                var endNotice = string.Create(CultureInfo.GetCultureInfo("de-CH"),
                    $"Das {exchange}-Archiv reicht bis {end:dd.MM.yyyy HH:mm} UTC (letzte Tagesdatei) – der Zeitraum endet dort.");
                notice = notice == null ? endNotice : $"{notice} {endNotice}";
            }

            return new DataRangeResult(requested.From, requested.To, first, count, notice);
        }

        private async Task<DataRangeResult> EnsureArchiveFundingCoreAsync(string exchange, string symbol, DateTime from, DateTime to,
            IProgress<DataLoadProgress>? progress, CancellationToken ct)
        {
            var archive = RequireArchive(exchange);
            var key = ArchiveKey(exchange);
            var requested = AlignedRange(from, to, FundingStep);
            if (!requested.IsEmpty)
            {
                await _downloadLock.WaitAsync(ct);
                try
                {
                    var currentMonth = ArchiveFile.Month(DateTime.UtcNow).Start;
                    var missing = CoverageCalculator.Missing(requested, await GetCoverageAsync(key, symbol, FundingKind, 0));
                    var months = missing.SelectMany(ArchivePlanner.MonthsOf).Distinct().ToList();
                    var viaRest = new List<TimeRange>();
                    using var downloads = new ArchivePrefetch<IReadOnlyList<FundingPoint>?>(month => month.End <= currentMonth
                        ? archive.GetFundingAsync(exchange, symbol, month.Start, ct)
                        : Task.FromResult<IReadOnlyList<FundingPoint>?>(null));
                    for (var i = 0; i < months.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report(new DataLoadProgress("Funding", i, months.Count));
                        var month = months[i];
                        var points = await downloads.TakeAsync(months, i);
                        if (points != null)
                        {
                            await ReplaceFundingAsync(key, symbol, month.Range, points);
                            continue;
                        }

                        viaRest.AddRange(missing
                            .Where(range => range.From < month.End && month.Start < range.To)
                            .Select(range => new TimeRange(range.From > month.Start ? range.From : month.Start, range.To < month.End ? range.To : month.End)));
                    }

                    // Not archived (yet): the exchange's REST history, under its own coverage kind so the month's file
                    // still replaces it later.
                    var restCoverage = await GetCoverageAsync(key, symbol, FundingRestKind, 0);
                    var pageSize = _source.GetFundingPageSize(exchange);
                    var windows = viaRest
                        .SelectMany(range => CoverageCalculator.Missing(range, restCoverage))
                        .SelectMany(range => CoverageCalculator.SplitIntoWindows(range, FundingStep, pageSize))
                        .ToList();
                    for (var i = 0; i < windows.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report(new DataLoadProgress("Funding", i, windows.Count));
                        var points = await _source.GetFundingHistoryAsync(exchange, symbol, windows[i].From, windows[i].To, ct);
                        await StoreFundingAsync(key, symbol, windows[i], points, FundingRestKind);
                    }

                    progress?.Report(new DataLoadProgress("Funding", months.Count, months.Count));
                }
                finally
                {
                    await CompactCoverageAsync(key, symbol, FundingKind, 0);
                    await CompactCoverageAsync(key, symbol, FundingRestKind, 0);
                    _downloadLock.Release();
                }
            }

            var (count, first) = await CountAsync("SELECT COUNT(*), MIN(Time) FROM FundingRates " +
                                                  "WHERE Exchange = $exchange AND Symbol = $symbol AND Time >= $from AND Time < $to",
                key, symbol, intervalSec: null, requested);
            var notice = count > 0 && first is { } start && start - requested.From > MaxFundingInterval
                ? string.Create(CultureInfo.GetCultureInfo("de-CH"), $"Funding-Historie erst ab {start:dd.MM.yyyy HH:mm} UTC – davor ohne Funding simuliert.")
                : null;
            return new DataRangeResult(requested.From, requested.To, first, count, notice);
        }

        /// <summary>A month's archived funding replaces whatever REST delivered for it before (settlement times can
        /// differ by milliseconds between the two, so the month is replaced as a whole). Differences are logged.</summary>
        private async Task ReplaceFundingAsync(string exchange, string symbol, TimeRange month, IReadOnlyList<FundingPoint> points)
        {
            using var connection = await OpenConnectionAsync();
            using var transaction = connection.BeginTransaction();

            var select = connection.CreateCommand();
            select.Transaction = transaction;
            select.CommandText = "SELECT Time, Rate FROM FundingRates WHERE Exchange = $exchange AND Symbol = $symbol AND Time >= $from AND Time < $to";
            select.Parameters.AddWithValue("$exchange", exchange);
            select.Parameters.AddWithValue("$symbol", symbol);
            select.Parameters.AddWithValue("$from", ToUnixSeconds(month.From));
            select.Parameters.AddWithValue("$to", ToUnixSeconds(month.To));
            var previous = new Dictionary<long, string>();
            using (var reader = await select.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    previous[reader.GetInt64(0)] = reader.GetString(1);
                }
            }

            if (previous.Count > 0)
            {
                var differing = points.Count(p => !previous.TryGetValue(ToUnixSeconds(p.Time), out var rate) || rate != DecimalText.Format(p.Rate));
                System.Diagnostics.Debug.WriteLine($"[BacktestDataStore] {exchange} {symbol} funding {month.From:yyyy-MM}: archive replaces {previous.Count} REST " +
                                                   $"settlements, {differing} of {points.Count} differ");
            }

            var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM FundingRates WHERE Exchange = $exchange AND Symbol = $symbol AND Time >= $from AND Time < $to";
            delete.Parameters.AddWithValue("$exchange", exchange);
            delete.Parameters.AddWithValue("$symbol", symbol);
            delete.Parameters.AddWithValue("$from", ToUnixSeconds(month.From));
            delete.Parameters.AddWithValue("$to", ToUnixSeconds(month.To));
            await delete.ExecuteNonQueryAsync();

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

            await InsertCoverageAsync(connection, transaction, exchange, symbol, FundingKind, 0, month);
            transaction.Commit();
        }

        /// <summary>
        /// Keeps the downloads of the next <see cref="ArchiveDownloadsInParallel"/> files running while the caller stores
        /// one after the other (SQLite has one writer anyway). Keyed by file, so the caller may insert files (a month's
        /// days) behind the current one.
        /// </summary>
        private sealed class ArchivePrefetch<T>(Func<ArchiveFile, Task<T>> download) : IDisposable
        {
            private readonly Dictionary<ArchiveFile, Task<T>> _running = [];

            public Task<T> TakeAsync(IReadOnlyList<ArchiveFile> files, int index)
            {
                for (var next = index; next < files.Count && next < index + ArchiveDownloadsInParallel; next++)
                {
                    if (!_running.ContainsKey(files[next]))
                    {
                        _running[files[next]] = download(files[next]);
                    }
                }

                var task = _running[files[index]];
                _running.Remove(files[index]);
                return task;
            }

            /// <summary>Downloads nobody waits for any more (cancel, error) must not end as unobserved exceptions.</summary>
            public void Dispose()
            {
                foreach (var task in _running.Values)
                {
                    _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                }

                _running.Clear();
            }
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

                // Migration steps, one per schema version - add "if (version < 4) { ... }" for the next change.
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

                // 3: Bitget's 6h/12h/1D candles were stored with their UTC+8 open (16:00 UTC) - off the interval grid, so
                // every series containing one threw and the bot chart's 1D stayed empty. They're now fetched on the UTC grid;
                // the misaligned ones go, together with the coverage of their series so it is fetched again.
                if (version < 3)
                {
                    using var transaction = connection.BeginTransaction();
                    var migrate = connection.CreateCommand();
                    migrate.Transaction = transaction;
                    migrate.CommandText =
                        "DELETE FROM Coverage WHERE Kind = 'Candles' AND EXISTS (SELECT 1 FROM PerpCandles p WHERE p.Exchange = Coverage.Exchange " +
                        "  AND p.Symbol = Coverage.Symbol AND p.IntervalSec = Coverage.IntervalSec AND p.OpenTime % p.IntervalSec <> 0);" +
                        "DELETE FROM PerpCandles WHERE OpenTime % IntervalSec <> 0;" +
                        "PRAGMA user_version = 3;";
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
