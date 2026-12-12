using System.Diagnostics;
using System.Threading.Channels;
using CoinMonsterMaui.Net.Data;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;
using CryptoManager.Net.Bots.Optimization;

namespace CoinMonsterMaui.Net.Services.Bots
{
    /// <summary>What the "Optimieren" dialog asks for (PLAN_Bot-Optimierer.md §2).</summary>
    /// <param name="Template">The panel's configuration with the dialog's direction and leverage - pair, margin mode
    /// and margin stay fixed for every candidate.</param>
    /// <param name="Settings">The run's assumptions (<see cref="BacktestAssumptions.ForRun"/>).</param>
    /// <param name="PeriodLabel">How the period is shown ("Letzte 365 Tage").</param>
    /// <param name="Robustness">O4: the checks of the finalists (walk-forward on or off); null = none.</param>
    public sealed record OptimizationRequest(
        DcaBotConfig Template,
        BacktestSettings Settings,
        DateTime From,
        DateTime To,
        string PeriodLabel,
        OptimizationGoal Goal,
        OptimizationLimits Limits,
        OptimizationEffort Effort,
        RobustnessSettings? Robustness);

    /// <summary>The job of this app session - running or the last one.</summary>
    /// <param name="JobId">Null while the data loads (the job is stored once it can run).</param>
    /// <param name="PhaseText">German status line ("Lade Kursdaten … 3/12", "Optimiere …").</param>
    /// <param name="Fraction">0..1 of the current phase, null while unknown.</param>
    public sealed record OptimizationRunState(
        long? JobId,
        string Name,
        OptimizationRequest Request,
        OptimizationJobStatus Status,
        string PhaseText,
        double? Fraction,
        OptimizationProgress? Progress,
        string? Error,
        DateTime StartedAt,
        int Threads);

    /// <summary>
    /// Runs optimization jobs in the background (O3, PLAN §8 "App"): loads the data once like a backtest
    /// (<see cref="BacktestService.LoadRunDataAsync"/>), stores the job, the market features of its parts and every
    /// evaluation (one transaction per batch, written next to the search, so storing doesn't slow it down) and its
    /// ranking at the end. One job at a time; cancellable. A singleton: the page may be left and opened again, the job
    /// goes on and the page shows it again (<see cref="Current"/>, <see cref="Changed"/>).
    /// </summary>
    public sealed class OptimizationService
    {
        public const string StrategyName = "LatinHypercube+SuccessiveHalving+Evolutionary v1";

        /// <summary>O4: the strategy plus the finalists' checks.</summary>
        public const string RobustStrategyName = StrategyName + "+Robustness v1";
        public const ulong DefaultSeed = 1;

        private readonly BacktestService _backtests;
        private readonly BotStore _store;
        private CancellationTokenSource? _cts;
        private int _running;

        public OptimizationService(BacktestService backtests, BotStore store)
        {
            _backtests = backtests;
            _store = store;
        }

        /// <summary>Threads of a job: all cores but one, so the app stays responsive.</summary>
        public static int Threads => Math.Max(1, Environment.ProcessorCount - 1);

        public bool IsRunning => Volatile.Read(ref _running) == 1;

        public OptimizationRunState? Current { get; private set; }

        /// <summary>Any change of <see cref="Current"/> - raised on a background thread.</summary>
        public event Action? Changed;

        /// <summary>A job ended (completed, cancelled or failed) - its id; raised on a background thread.</summary>
        public event Action<long>? JobFinished;

        /// <exception cref="InvalidOperationException">A job is already running.</exception>
        public void Start(OptimizationRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            {
                throw new InvalidOperationException("Es läuft bereits eine Optimierung.");
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            var template = request.Template;
            var name = $"{template.Symbol} {(template.Direction == TradeDirection.Long ? "Long" : "Short")} {template.Leverage:0.##}x · {request.PeriodLabel} · " +
                       OptimizationEfforts.Label(request.Effort) + (request.Robustness is { WalkForward: true } ? " · Walk-Forward" : string.Empty);
            Update(new OptimizationRunState(null, name, request, OptimizationJobStatus.Running, "Lade Kursdaten …", null, null, null, DateTime.UtcNow, Threads));
            _ = Task.Run(() => RunAsync(request, name, cts.Token));
        }

        public void Cancel() => _cts?.Cancel();

        private async Task RunAsync(OptimizationRequest request, string name, CancellationToken ct)
        {
            var stopwatch = Stopwatch.StartNew();
            long? jobId = null;
            try
            {
                var dataProgress = new SyncProgress<BacktestProgress>(p => Update(Current! with { PhaseText = p.Text, Fraction = p.Fraction }));
                // I4: every feature a candidate can read, once for the whole job (over one history), shared by all runs.
                var universe = ParameterSpace.FeatureUniverse(request.Template);
                var data = await _backtests.LoadRunDataAsync(request.Template, request.Settings, request.From, request.To, dataProgress, ct, universe);
                var job = new OptimizationJob
                {
                    Template = request.Template,
                    Candles = data.Candles,
                    Funding = data.Funding,
                    MarkPrices = data.MarkPrices,
                    Rules = data.Symbol.Rules,
                    Settings = request.Settings,
                    Objective = new OptimizationObjective(request.Goal, request.Limits),
                    Budget = OptimizationEfforts.Budget(request.Effort),
                    Seed = DefaultSeed,
                    MaxDegreeOfParallelism = Threads,
                    Robustness = request.Robustness,
                    MarketContext = data.MarketContext,
                    // The panel's setting at the start, for "Ihre Einstellung" in the ranking.
                    CompareTemplate = true
                };

                var fingerprint = BacktestRunner.Fingerprint(data.Candles, data.Funding, request.Settings, data.MarkPrices);
                var notices = data.Notices.Concat(data.Symbol.Assumptions).ToList();
                if (data.MarketContext is { } features)
                {
                    notices.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"Indikatoren einmal für den Job berechnet und von allen Kandidaten geteilt: {features.Definitions.Count} Merkmale, " +
                        $"{features.MemoryBytes / 1024.0 / 1024.0:0.0} MB."));
                }
                jobId = await _store.InsertOptimizationJobAsync(name, job, request.Effort, job.Robustness == null ? StrategyName : RobustStrategyName,
                    data.DataExchange, data.Source.Symbol, data.Range.From, data.Range.To, fingerprint, notices);
                Update(Current! with { JobId = jobId, PhaseText = "Marktmerkmale und „Halten“ …", Fraction = null });

                // Every part of the period the job may evaluate on - their market features and "hold".
                var parts = job.Plan.Parts;
                var segments = await Task.Run(() => parts.AsParallel().AsOrdered().WithCancellation(ct).Select(p => MarketSegment.Of(job, p, ct)).ToList(), ct);
                await _store.InsertOptimizationSegmentsAsync(jobId.Value, segments);

                Update(Current! with { PhaseText = "Optimiere …", Fraction = 0 });
                var result = await RunSearchAsync(jobId.Value, job, stopwatch, ct);

                var status = result.Cancelled ? OptimizationJobStatus.Cancelled : OptimizationJobStatus.Completed;
                await _store.FinishOptimizationJobAsync(jobId.Value, status, result, null, stopwatch.ElapsedMilliseconds);
                Update(Current! with
                {
                    Status = status,
                    PhaseText = result.Cancelled ? "Abgebrochen" : "Fertig",
                    Fraction = result.Cancelled ? null : 1
                });
            }
            catch (Exception ex) when (ex is OperationCanceledException || ct.IsCancellationRequested)
            {
                // Cancelled while loading or preparing - the search itself ends normally with Cancelled.
                if (jobId != null)
                {
                    await TryFinishAsync(jobId.Value, OptimizationJobStatus.Cancelled, null, stopwatch.ElapsedMilliseconds);
                }

                Update(Current! with { Status = OptimizationJobStatus.Cancelled, PhaseText = "Abgebrochen", Fraction = null });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Optimization] job failed: {ex}");
                var message = ex is MarketDataException ? ex.Message : $"Optimierung fehlgeschlagen: {ex.Message}";
                if (jobId != null)
                {
                    await TryFinishAsync(jobId.Value, OptimizationJobStatus.Failed, message, stopwatch.ElapsedMilliseconds);
                }

                Update(Current! with { Status = OptimizationJobStatus.Failed, PhaseText = "Fehlgeschlagen", Fraction = null, Error = message });
            }
            finally
            {
                _cts?.Dispose();
                _cts = null;
                Volatile.Write(ref _running, 0);
                Changed?.Invoke();
                if (jobId != null)
                {
                    JobFinished?.Invoke(jobId.Value);
                }
            }
        }

        /// <summary>The search on its own thread; every batch goes into a channel and is stored by a writer next to it.</summary>
        private async Task<OptimizationResult> RunSearchAsync(long jobId, OptimizationJob job, Stopwatch stopwatch, CancellationToken ct)
        {
            var mainPart = job.Plan.Main;
            var batches = Channel.CreateUnbounded<OptimizationProgress>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            var writer = Task.Run(async () =>
            {
                await foreach (var batch in batches.Reader.ReadAllAsync())
                {
                    await _store.InsertOptimizationBatchAsync(jobId, batch.NewEvaluations, mainPart);
                    await _store.UpdateOptimizationProgressAsync(jobId, batch.Runs, batch.Candidates, batch.Best?.Score, stopwatch.ElapsedMilliseconds);
                }
            });

            var progress = new SyncProgress<OptimizationProgress>(p =>
            {
                batches.Writer.TryWrite(p);
                Update(Current! with
                {
                    Progress = p,
                    Fraction = (double)p.Runs / p.Budget,
                    PhaseText = p.Phase == OptimizationPhase.Robustness ? "Prüfe die Finalisten (Walk-Forward, versetzte Starts, Nachbarn) …" : "Optimiere …"
                });
            });

            try
            {
                return await Task.Factory.StartNew(() => OptimizationRunner.Run(job, progress, ct), CancellationToken.None, TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
            }
            finally
            {
                batches.Writer.Complete();
                await writer; // everything the search reported is stored before the job counts as finished
            }
        }

        private async Task TryFinishAsync(long jobId, OptimizationJobStatus status, string? error, long durationMs)
        {
            try
            {
                await _store.FinishOptimizationJobAsync(jobId, status, null, error, durationMs);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Optimization] storing the end of job {jobId} failed: {ex}");
            }
        }

        private void Update(OptimizationRunState state)
        {
            Current = state;
            Changed?.Invoke();
        }

        /// <summary>Reports on the reporting thread - <see cref="Progress{T}"/> would post to a captured context.</summary>
        private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
        {
            public void Report(T value) => report(value);
        }
    }
}
