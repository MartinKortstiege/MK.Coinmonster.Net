using System.Collections.Concurrent;
using System.Diagnostics;
using CoinMonsterMaui.Net.Data;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Gates;
using CryptoManager.Net.Bots.Indicators;
using CryptoManager.Net.Bots.Market;

namespace CoinMonsterMaui.Net.Services.Bots
{
    /// <summary>German progress line for the panel footer ("Lade Kursdaten … 12/44", "Simuliere … 40 %").</summary>
    /// <param name="Fraction">0..1, or null while the total is unknown.</param>
    public sealed record BacktestProgress(string Text, double? Fraction);

    /// <param name="FromStore">True when an identical run (same <see cref="BacktestRunKey"/>) was already stored and
    /// is returned instead of simulating again.</param>
    public sealed record BacktestRunOutcome(StoredBacktestRun Run, BacktestResult Result, bool FromStore);

    /// <summary>Where a backtest of a pair reads its candles and funding: the archive's exchange and perpetual, and the
    /// exclusive end of its published data.</summary>
    public sealed record BacktestDataSource(string Exchange, string Symbol, DateTime End);

    /// <summary>The loaded inputs of a backtest (<see cref="BacktestService.LoadRunDataAsync"/>).</summary>
    /// <param name="DataExchange">Store key of the candles (e.g. "Binance-Archiv").</param>
    /// <param name="Range">What the archive had of the requested period - Range.From/To read the same candles again.</param>
    /// <param name="Notices">German notices of the loading (data starts later, funding unavailable, …).</param>
    public sealed record BacktestRunData(
        PerpSymbolInfo Symbol,
        BacktestDataSource Source,
        string DataExchange,
        DataRangeResult Range,
        CandleSeries Candles,
        IReadOnlyList<FundingPoint>? Funding,
        CandleSeries? MarkPrices,
        IReadOnlyList<string> Notices)
    {
        /// <summary>The indicator features over the history and the period (I1); null without features.</summary>
        public IndicatorMarketContextProvider? MarketContext { get; init; }
    }

    /// <summary>
    /// Runs a backtest end to end (story DCA-4 AK 5-7, ARCHITEKTUR §7.4): make the perpetual 1m data (and funding)
    /// available, look for a stored identical run, otherwise simulate on a background thread, store the result.
    /// One run at a time; cancellable at every step - the data store keeps only complete download windows.
    /// </summary>
    /// <remarks>Candles and funding ALWAYS come from Binance's zip archive, trading rules and fees from the
    /// configuration's exchange (decided 2026-10-26, ARCHITEKTUR §12.1a) - a Bybit configuration is tested on Binance
    /// prices with Bybit's tick size, quantity step, leverage, maintenance margin and fees.</remarks>
    public sealed class BacktestService
    {
        /// <summary>Hourly candles compared for the price unit check - a day, so the two exchanges surely share one.</summary>
        private static readonly TimeSpan UnitCheckWindow = TimeSpan.FromHours(24);

        /// <summary>How the app validates configurations: its backtests feed indicator features (I2), so entry
        /// conditions on them are allowed here - unlike on a host without them (the server until P9/P11).</summary>
        public static DcaValidationContext ValidationContext { get; } = DcaValidationContext.Default with { IndicatorsAvailable = true };

        private readonly BacktestDataStore _data;
        private readonly BotStore _store;
        private readonly IPerpMarketDataSource _source;
        private readonly IBacktestScorer _scorer = DefaultBacktestScorer.Instance;

        /// <summary>"Bybit|BTCUSDT" → its checked archive counterpart ("BTCUSDT"); only successes are kept.</summary>
        private readonly ConcurrentDictionary<string, string> _archiveSymbols = new(StringComparer.OrdinalIgnoreCase);
        private int _running;

        public BacktestService(BacktestDataStore data, BotStore store, IPerpMarketDataSource source)
        {
            _data = data;
            _store = store;
            _source = source;
        }

        public bool IsRunning => Volatile.Read(ref _running) == 1;

        /// <summary>A run was stored (not raised for runs found in the store).</summary>
        public event Action<StoredBacktestRun>? RunCompleted;

        /// <summary>
        /// The archive perpetual a backtest of this pair runs on (D2) and how far its data reaches. For another exchange
        /// than the archive's: the counterpart with the same base/quote, checked once per app run against the price of
        /// the newest common hour (prefix contracts like 1000PEPE, or the same ticker for another coin, are refused).
        /// </summary>
        /// <exception cref="MarketDataException">No usable counterpart, no archive files, or an exchange is unreachable
        /// (German message).</exception>
        public async Task<BacktestDataSource> GetDataSourceAsync(string exchange, string symbol, CancellationToken ct = default)
        {
            var archiveExchange = _data.ArchiveExchange ?? throw new MarketDataException("Kein Kursarchiv eingerichtet – kein Backtest möglich.");
            var archiveSymbol = string.Equals(exchange, archiveExchange, StringComparison.OrdinalIgnoreCase)
                ? symbol
                : await GetArchiveSymbolAsync(exchange, symbol, archiveExchange, ct);
            var end = await _data.GetArchiveEndAsync(archiveExchange, archiveSymbol, ct)
                      ?? throw new MarketDataException($"Für {archiveSymbol} gibt es keine Dateien im {archiveExchange}-Archiv – kein Backtest möglich.");
            return new BacktestDataSource(archiveExchange, archiveSymbol, end);
        }

        private async Task<string> GetArchiveSymbolAsync(string exchange, string symbol, string archiveExchange, CancellationToken ct)
        {
            var key = $"{exchange}|{symbol}";
            if (_archiveSymbols.TryGetValue(key, out var known))
            {
                return known;
            }

            var info = await _data.GetSymbolInfoAsync(exchange, symbol, ct);
            var archiveSymbols = await _data.GetSymbolsAsync(archiveExchange, ct);
            var counterpart = BacktestDataSourceMapping.FindCounterpart(info, archiveSymbols)
                              ?? throw new MarketDataException(BacktestDataSourceMapping.NoCounterpartMessage(info, archiveExchange,
                                  BacktestDataSourceMapping.FindPrefixedVariant(info, archiveSymbols)));

            // Price unit check on REST hours of both - only a plausibility check, the backtest data itself is the archive's.
            var hour = TimeSpan.FromHours(1);
            var to = CoverageCalculator.Floor(DateTime.UtcNow, hour);
            var candidate = await _source.GetKlinesAsync(exchange, symbol, hour, to - UnitCheckWindow, to, ct);
            var reference = await _source.GetKlinesAsync(archiveExchange, counterpart.Symbol, hour, to - UnitCheckWindow, to, ct);
            var comparison = BacktestDataSourceMapping.Compare(candidate, reference)
                             ?? throw new MarketDataException($"Preis-Einheit von {symbol} gegenüber {archiveExchange} {counterpart.Symbol} konnte nicht geprüft " +
                                                              "werden (keine gemeinsame Stunde) – Backtest nicht möglich.");
            if (!BacktestDataSourceMapping.IsSameUnit(comparison))
            {
                throw new MarketDataException(BacktestDataSourceMapping.UnitMismatchMessage(info, counterpart, comparison));
            }

            _archiveSymbols[key] = counterpart.Symbol;
            return counterpart.Symbol;
        }

        /// <param name="configId">The saved configuration this run belongs to, if any.</param>
        /// <param name="name">Display name of the run (the configuration's name or "BTCUSDT Long").</param>
        /// <exception cref="InvalidOperationException">Another run is still in progress.</exception>
        /// <exception cref="MarketDataException">Symbol rules or market data could not be loaded (German message).</exception>
        /// <exception cref="OperationCanceledException">Cancelled.</exception>
        /// <param name="features">Indicator features the bot reads (I1; from I2 on out of the configuration) - their
        /// history before the period is loaded too; null/empty = a run as before, with the same key.</param>
        public async Task<BacktestRunOutcome> RunAsync(DcaBotConfig config, BacktestSettings settings, DateTime from, DateTime to, long? configId,
            string name, IProgress<BacktestProgress>? progress, CancellationToken ct, IReadOnlyCollection<FeatureDefinition>? features = null)
        {
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            {
                throw new InvalidOperationException("Es läuft bereits ein Backtest.");
            }

            try
            {
                return await RunCoreAsync(config, settings, from, to, configId, name, progress, ct, features);
            }
            finally
            {
                Volatile.Write(ref _running, 0);
            }
        }

        private async Task<BacktestRunOutcome> RunCoreAsync(DcaBotConfig config, BacktestSettings settings, DateTime from, DateTime to, long? configId,
            string name, IProgress<BacktestProgress>? progress, CancellationToken ct, IReadOnlyCollection<FeatureDefinition>? features)
        {
            var data = await LoadRunDataAsync(config, settings, from, to, progress, ct, features);
            var (symbol, candles, funding, markPrices) = (data.Symbol, data.Candles, data.Funding, data.MarkPrices);
            var runKey = BacktestRunKey.Compute(DcaEngine.EngineVersion, DcaDynamics.RunHash(config),
                BacktestRunner.Fingerprint(candles, funding, settings, markPrices), settings, BacktestRunner.EffectiveRules(symbol.Rules, settings),
                data.MarketContext?.Identity);
            if (await _store.FindRunByKeyAsync(runKey) is { } stored && await _store.GetRunResultAsync(stored.Id) is { } storedResult)
            {
                if (storedResult.Benchmark == null)
                {
                    storedResult = storedResult with
                    {
                        Benchmark = await Task.Run(() => HoldBenchmark.Run(config, candles, funding, symbol.Rules, settings, ct, markPrices), ct)
                    };
                    await _store.UpdateRunResultAsync(stored.Id, storedResult);
                }

                return new BacktestRunOutcome(stored, storedResult, FromStore: true);
            }

            var simulationProgress = progress == null ? null : new Progress<double>(f =>
                progress.Report(new BacktestProgress($"Simuliere … {f:P0}", f)));
            var stopwatch = Stopwatch.StartNew();
            var result = await Task.Run(() => BacktestRunner.Run(config, candles, funding, symbol.Rules, settings, data.MarketContext, simulationProgress, ct,
                markPrices), ct);
            stopwatch.Stop();
            result = result with { Info = result.Info with { DataExchange = data.DataExchange, DataSymbol = data.Source.Symbol } };

            progress?.Report(new BacktestProgress("Vergleich „halten“ …", null));
            result = result with { Benchmark = await Task.Run(() => HoldBenchmark.Run(config, candles, funding, symbol.Rules, settings, ct, markPrices), ct) };

            if (data.Notices.Count > 0 || symbol.Assumptions.Count > 0)
            {
                result = result with { Notices = [.. data.Notices, .. symbol.Assumptions, .. result.Notices] };
            }

            progress?.Report(new BacktestProgress("Speichere …", null));
            var run = await _store.InsertRunAsync(configId, name, config, result, _scorer.Score(result.Metrics), _scorer.Version, stopwatch.ElapsedMilliseconds);
            RunCompleted?.Invoke(run);
            return new BacktestRunOutcome(run, result, FromStore: false);
        }

        /// <summary>
        /// DCA-21: the levels of the configuration's level TP as the bot would see them at the close of the newest archived
        /// candle (the archive ends a day or two back) - for the panel's preview. Null without the block.
        /// </summary>
        /// <exception cref="MarketDataException">The market data could not be loaded.</exception>
        public async Task<(MarketContext Context, DateTime AsOf)?> GetLevelContextAsync(DcaBotConfig config, CancellationToken ct = default)
        {
            var features = LevelFeatures(config);
            if (features.Count == 0)
            {
                return null;
            }

            var to = DateTime.UtcNow;
            var data = await LoadRunDataAsync(config, new BacktestSettings { FundingMode = FundingMode.Off, LiquidationTrigger = LiquidationTrigger.LastPrice },
                to.AddDays(-3), to, null, ct, features);
            var asOf = data.Candles.LastOpenTime!.Value.AddMinutes(1);
            return data.MarketContext?.GetContext(asOf) is { } context ? (context, asOf) : null;
        }

        /// <summary>The features of the level TP's and the level SL's families (DCA-21/22).</summary>
        public static IReadOnlyList<FeatureDefinition> LevelFeatures(DcaBotConfig config)
            => (DcaDynamics.LevelTakeProfit(config) is { } levelTp ? LevelModel.Features(levelTp.Families, levelTp.SwingPct) : [])
                .Concat(DcaDynamics.LevelStopLoss(config) is { } levelSl ? LevelModel.Features(levelSl.Families, levelSl.SwingPct) : [])
                .Distinct()
                .OrderBy(f => f.Name, StringComparer.Ordinal)
                .ToList();

        /// <summary>
        /// Everything a backtest of the configuration runs on: rules and fees of its exchange, candles, funding and
        /// mark prices of the archive (D2/D3) for [from, to) - loaded the same way for a backtest and an optimization
        /// job (O3), so a candidate's whole-period evaluation and its backtest share the <see cref="BacktestRunKey"/>.
        /// </summary>
        /// <param name="features">Indicator features (I1): the candles from <see cref="FeatureDefinition.MaxWarmup"/> before
        /// the period on are loaded as well and feed an <see cref="IndicatorMarketContextProvider"/>; the simulation still
        /// starts at the period's start. A feature without enough history is "not available" until it has (notice).
        /// Null = what the configuration's entry conditions need (I2).</param>
        /// <exception cref="MarketDataException">Rules or market data could not be loaded, or there are no candles.</exception>
        public async Task<BacktestRunData> LoadRunDataAsync(DcaBotConfig config, BacktestSettings settings, DateTime from, DateTime to,
            IProgress<BacktestProgress>? progress, CancellationToken ct, IReadOnlyCollection<FeatureDefinition>? features = null)
        {
            features ??= IndicatorGates.RequiredFeatures(config);
            // Rules and fees of the configuration's exchange, candles and funding of the archive (D2).
            progress?.Report(new BacktestProgress("Lade Handelsregeln …", null));
            var symbol = await _data.GetSymbolInfoAsync(config.Exchange, config.Symbol, ct);
            var source = await GetDataSourceAsync(config.Exchange, config.Symbol, ct);

            var dataProgress = progress == null ? null : new Progress<DataLoadProgress>(p =>
                progress.Report(new BacktestProgress($"Lade {p.Stage} … {p.Done}/{p.Total}", p.Total > 0 ? (double)p.Done / p.Total : null)));

            var dataExchange = BacktestDataStore.ArchiveKey(source.Exchange);
            var range = await _data.EnsureArchiveRangeAsync(source.Exchange, source.Symbol, from, to, dataProgress, ct);

            IReadOnlyList<FundingPoint>? funding = null;
            var notices = new List<string>();
            if (range.Notice != null)
            {
                notices.Add(range.Notice);
            }

            if (settings.FundingMode == FundingMode.Historical)
            {
                try
                {
                    var fundingRange = await _data.EnsureArchiveFundingRangeAsync(source.Exchange, source.Symbol, range.From, range.To, dataProgress, ct);
                    if (fundingRange.Notice != null)
                    {
                        notices.Add(fundingRange.Notice);
                    }

                    funding = await _data.LoadFundingAsync(dataExchange, source.Symbol, range.From, range.To, ct);
                }
                catch (MarketDataException ex)
                {
                    // The run itself then falls back to "no funding" and says so in its notices.
                    notices.Add(ex.Message);
                }
            }

            // D3: liquidation on the mark price - its candles from the same archive files (mark price variant). Missing
            // minutes fall back to the last price; the run reports them.
            CandleSeries? markPrices = null;
            if (settings.LiquidationTrigger == LiquidationTrigger.MarkPrice)
            {
                await _data.EnsureArchiveRangeAsync(source.Exchange, source.Symbol, range.From, range.To, dataProgress, ct, ArchivePrice.Mark);
                markPrices = await _data.LoadSeriesAsync(BacktestDataStore.ArchiveMarkKey(source.Exchange), source.Symbol, range.From, range.To, ct: ct);
            }

            // I1: indicator features need the history before the period (from a UTC day start, so the first 1h/4h/1d
            // candle is whole). One series from there to the end; the simulation is its slice from the period's start.
            var historyFrom = range.From;
            if (features is { Count: > 0 })
            {
                historyFrom = FeatureDefinition.HistoryStart(features, range.From);
                progress?.Report(new BacktestProgress("Lade Historie für Indikatoren …", null));
                await _data.EnsureArchiveRangeAsync(source.Exchange, source.Symbol, historyFrom, range.From, dataProgress, ct);
            }

            progress?.Report(new BacktestProgress("Lese Kursdaten …", null));
            var series = await _data.LoadSeriesAsync(dataExchange, source.Symbol, historyFrom, range.To, ct: ct);
            var start = series.IndexOf(range.From);
            var firstSimulated = start >= 0 ? start : ~start;
            var candles = series.Slice(firstSimulated, series.Count - firstSimulated);

            // Nothing to simulate - and a stored run without data has no period (seen live: "01.01.0001", which then
            // crashed the page when the chart tried to show it).
            if (candles.Count == 0)
            {
                throw new MarketDataException($"Für den gewählten Zeitraum hat das {source.Exchange}-Archiv keine 1m-Kerzen von {source.Symbol} – kein Backtest " +
                                              "möglich. Das Symbol wurde vermutlich erst später gelistet.");
            }

            IndicatorMarketContextProvider? marketContext = null;
            if (features is { Count: > 0 })
            {
                // DCA-20: an anchored VWAP reads the whole history in 1h candles - the archive's monthly 1h files since the
                // symbol's first one (~720 candles each; the same span in 1m would be years of files), daily ones for the
                // running month.
                CandleSeries? hours = null;
                if (features.Any(f => f.NeedsHourlyHistory))
                {
                    progress?.Report(new BacktestProgress("Lade 1h-Historie für Anchored VWAP …", null));
                    await _data.EnsureArchiveRangeAsync(source.Exchange, source.Symbol, BinanceArchiveFormat.ArchiveStart, range.To, dataProgress, ct,
                        interval: ArchiveInterval.OneHour);
                    hours = await _data.LoadSeriesAsync(dataExchange, source.Symbol, BinanceArchiveFormat.ArchiveStart, range.To, TimeSpan.FromHours(1), ct);
                    if (features.Any(f => f.Anchor == AvwapAnchor.Ath) && hours.FirstOpenTime is { } first)
                    {
                        notices.Add($"Anchored VWAP ATH: Anker ist das höchste Hoch im {source.Exchange}-Archiv seit {first:dd.MM.yyyy} – ein älteres ATH " +
                                    "(vor dem Perpetual-Handel) kennt der Bot nicht.");
                    }
                }

                progress?.Report(new BacktestProgress("Berechne Indikatoren …", null));
                // An optimization job's many features (I4) on several threads - the values are the same.
                marketContext = await Task.Run(() => new IndicatorMarketContextProvider(series, features, parallel: features.Count > 4, hours), ct);
                notices.AddRange(marketContext.AvailabilityNotices(candles.FirstOpenTime!.Value, range.To));
            }

            return new BacktestRunData(symbol, source, dataExchange, range, candles, funding, markPrices, notices) { MarketContext = marketContext };
        }

        /// <summary>
        /// A stored run from before the hold benchmark existed gets it now - from the locally stored market data, only
        /// if that is still exactly the run's (same candle count; it may have been deleted via "Daten verwalten").
        /// Stored with the run, so this happens once.
        /// </summary>
        public async Task<BacktestResult> EnsureBenchmarkAsync(StoredBacktestRun run, BacktestResult result, CancellationToken ct = default)
        {
            if (result.Benchmark != null || result.Info.Candles == 0)
            {
                return result;
            }

            var config = run.Config;
            var (dataExchange, dataSymbol) = DataSourceOf(run, result);
            var candles = await _data.LoadSeriesAsync(dataExchange, dataSymbol, run.From, run.To, ct: ct);
            if (candles.Count != result.Info.Candles)
            {
                return result;
            }

            var funding = run.Settings.FundingMode == FundingMode.Historical
                ? await _data.LoadFundingAsync(dataExchange, dataSymbol, run.From, run.To, ct)
                : null;
            var markPrices = run.Settings.LiquidationTrigger == LiquidationTrigger.MarkPrice && BacktestDataStore.ArchiveExchangeOf(dataExchange) is { } archive
                ? await _data.LoadSeriesAsync(BacktestDataStore.ArchiveMarkKey(archive), dataSymbol, run.From, run.To, ct: ct)
                : null;
            var completed = result with
            {
                Benchmark = await Task.Run(() => HoldBenchmark.Run(config, candles, funding, result.Info.Rules, run.Settings, ct, markPrices), ct)
            };
            await _store.UpdateRunResultAsync(run.Id, completed);
            return completed;
        }

        /// <summary>Store key and symbol a run's candles were read from - runs from before D1 read the configuration's
        /// exchange.</summary>
        public static (string Exchange, string Symbol) DataSourceOf(StoredBacktestRun run, BacktestResult result)
            => (result.Info.DataExchange ?? run.Config.Exchange, result.Info.DataSymbol ?? run.Config.Symbol);
    }
}
