using System.Diagnostics;
using CoinMonsterMaui.Net.Data;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;

namespace CoinMonsterMaui.Net.Services.Bots
{
    /// <summary>German progress line for the panel footer ("Lade Kursdaten … 12/44", "Simuliere … 40 %").</summary>
    /// <param name="Fraction">0..1, or null while the total is unknown.</param>
    public sealed record BacktestProgress(string Text, double? Fraction);

    /// <param name="FromStore">True when an identical run (same <see cref="BacktestRunKey"/>) was already stored and
    /// is returned instead of simulating again.</param>
    public sealed record BacktestRunOutcome(StoredBacktestRun Run, BacktestResult Result, bool FromStore);

    /// <summary>
    /// Runs a backtest end to end (story DCA-4 AK 5-7, ARCHITEKTUR §7.4): make the perpetual 1m data (and funding)
    /// available, look for a stored identical run, otherwise simulate on a background thread, store the result.
    /// One run at a time; cancellable at every step - the data store keeps only complete download windows.
    /// </summary>
    public sealed class BacktestService
    {
        private readonly BacktestDataStore _data;
        private readonly BotStore _store;
        private readonly IBacktestScorer _scorer = DefaultBacktestScorer.Instance;
        private int _running;

        public BacktestService(BacktestDataStore data, BotStore store)
        {
            _data = data;
            _store = store;
        }

        public bool IsRunning => Volatile.Read(ref _running) == 1;

        /// <summary>A run was stored (not raised for runs found in the store).</summary>
        public event Action<StoredBacktestRun>? RunCompleted;

        /// <summary>Exclusive end of the data a backtest of this pair can use: the end of the archive's newest daily file
        /// (D1, ARCHITEKTUR §12.1a), or null for exchanges without archive (their REST data reaches up to now).</summary>
        public async Task<DateTime?> GetDataEndAsync(string exchange, string symbol, CancellationToken ct = default)
            => _data.HasArchive(exchange) ? await _data.GetArchiveEndAsync(exchange, symbol, ct) : null;

        /// <param name="configId">The saved configuration this run belongs to, if any.</param>
        /// <param name="name">Display name of the run (the configuration's name or "BTCUSDT Long").</param>
        /// <exception cref="InvalidOperationException">Another run is still in progress.</exception>
        /// <exception cref="MarketDataException">Symbol rules or market data could not be loaded (German message).</exception>
        /// <exception cref="OperationCanceledException">Cancelled.</exception>
        public async Task<BacktestRunOutcome> RunAsync(DcaBotConfig config, BacktestSettings settings, DateTime from, DateTime to, long? configId,
            string name, IProgress<BacktestProgress>? progress, CancellationToken ct)
        {
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            {
                throw new InvalidOperationException("Es läuft bereits ein Backtest.");
            }

            try
            {
                return await RunCoreAsync(config, settings, from, to, configId, name, progress, ct);
            }
            finally
            {
                Volatile.Write(ref _running, 0);
            }
        }

        private async Task<BacktestRunOutcome> RunCoreAsync(DcaBotConfig config, BacktestSettings settings, DateTime from, DateTime to, long? configId,
            string name, IProgress<BacktestProgress>? progress, CancellationToken ct)
        {
            progress?.Report(new BacktestProgress("Lade Handelsregeln …", null));
            var symbol = await _data.GetSymbolInfoAsync(config.Exchange, config.Symbol, ct);

            var dataProgress = progress == null ? null : new Progress<DataLoadProgress>(p =>
                progress.Report(new BacktestProgress($"Lade {p.Stage} … {p.Done}/{p.Total}", p.Total > 0 ? (double)p.Done / p.Total : null)));

            // Binance: candles and funding only from the zip archive, under its own store key (decided 2026-10-26).
            var archive = _data.HasArchive(config.Exchange);
            var dataExchange = archive ? BacktestDataStore.ArchiveKey(config.Exchange) : config.Exchange;
            var range = archive
                ? await _data.EnsureArchiveRangeAsync(config.Exchange, config.Symbol, from, to, dataProgress, ct)
                : await _data.EnsureRangeAsync(config.Exchange, config.Symbol, from, to, dataProgress, ct);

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
                    var fundingRange = archive
                        ? await _data.EnsureArchiveFundingRangeAsync(config.Exchange, config.Symbol, range.From, range.To, dataProgress, ct)
                        : await _data.EnsureFundingRangeAsync(config.Exchange, config.Symbol, range.From, range.To, dataProgress, ct);
                    if (fundingRange.Notice != null)
                    {
                        notices.Add(fundingRange.Notice);
                    }

                    funding = await _data.LoadFundingAsync(dataExchange, config.Symbol, range.From, range.To, ct);
                }
                catch (MarketDataException ex)
                {
                    // The run itself then falls back to "no funding" and says so in its notices.
                    notices.Add(ex.Message);
                }
            }

            progress?.Report(new BacktestProgress("Lese Kursdaten …", null));
            var candles = await _data.LoadSeriesAsync(dataExchange, config.Symbol, range.From, range.To, ct: ct);

            // Nothing to simulate - and a stored run without data has no period (seen live: "01.01.0001", which then
            // crashed the page when the chart tried to show it).
            if (candles.Count == 0)
            {
                throw new MarketDataException($"Für den gewählten Zeitraum liefert {config.Exchange} keine 1m-Kursdaten – kein Backtest möglich. " +
                                              "Die 1m-Historie der Börse reicht vermutlich nicht so weit zurück.");
            }

            var runKey = BacktestRunKey.Compute(DcaEngine.EngineVersion, DcaConfigSchema.ComputeHash(config),
                BacktestRunner.Fingerprint(candles, funding, settings), settings, BacktestRunner.EffectiveRules(symbol.Rules, settings));
            if (await _store.FindRunByKeyAsync(runKey) is { } stored && await _store.GetRunResultAsync(stored.Id) is { } storedResult)
            {
                if (storedResult.Benchmark == null)
                {
                    storedResult = storedResult with { Benchmark = await Task.Run(() => HoldBenchmark.Run(config, candles, funding, symbol.Rules, settings, ct), ct) };
                    await _store.UpdateRunResultAsync(stored.Id, storedResult);
                }

                return new BacktestRunOutcome(stored, storedResult, FromStore: true);
            }

            var simulationProgress = progress == null ? null : new Progress<double>(f =>
                progress.Report(new BacktestProgress($"Simuliere … {f:P0}", f)));
            var stopwatch = Stopwatch.StartNew();
            var result = await Task.Run(() => BacktestRunner.Run(config, candles, funding, symbol.Rules, settings, null, simulationProgress, ct), ct);
            stopwatch.Stop();
            result = result with { Info = result.Info with { DataExchange = dataExchange, DataSymbol = config.Symbol } };

            progress?.Report(new BacktestProgress("Vergleich „halten“ …", null));
            result = result with { Benchmark = await Task.Run(() => HoldBenchmark.Run(config, candles, funding, symbol.Rules, settings, ct), ct) };

            if (notices.Count > 0 || symbol.Assumptions.Count > 0)
            {
                result = result with { Notices = [.. notices, .. symbol.Assumptions, .. result.Notices] };
            }

            progress?.Report(new BacktestProgress("Speichere …", null));
            var run = await _store.InsertRunAsync(configId, name, config, result, _scorer.Score(result.Metrics), _scorer.Version, stopwatch.ElapsedMilliseconds);
            RunCompleted?.Invoke(run);
            return new BacktestRunOutcome(run, result, FromStore: false);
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
            var completed = result with
            {
                Benchmark = await Task.Run(() => HoldBenchmark.Run(config, candles, funding, result.Info.Rules, run.Settings, ct), ct)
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
