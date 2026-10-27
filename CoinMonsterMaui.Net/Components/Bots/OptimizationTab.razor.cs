using System.Text;
using CoinMonsterMaui.Net.Data;
using CoinMonsterMaui.Net.Services.Bots;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Optimization;
using CryptoManager.Net.Bots.Parameters;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace CoinMonsterMaui.Net.Components.Bots
{
    /// <summary>Candidates of a job the page should act on ("Als Backtest speichern", "Vergleichen").</summary>
    public sealed record CandidateSelection(StoredOptimizationJob Job, IReadOnlyList<StoredOptimizationCandidate> Candidates);

    /// <summary>
    /// The "Optimierung" tab: follows <see cref="OptimizationService"/> (also after leaving and reopening the page),
    /// lists the stored jobs and shows a job's ranking from <see cref="BotStore"/>. Running a backtest (save, compare)
    /// and loading the panel are the page's - they go out as events.
    /// </summary>
    public partial class OptimizationTab : IDisposable
    {
        public const int RankingSize = 20;
        private static readonly TimeSpan RankingRefreshInterval = TimeSpan.FromSeconds(2);

        private IReadOnlyList<StoredOptimizationJob> _jobs = [];
        private IReadOnlyList<StoredOptimizationCandidate> _ranking = [];
        private readonly HashSet<long> _selected = [];
        private long _selectedJobId;
        private DateTime _lastRankingRefresh;
        private bool _refreshing;
        private bool _exporting;
        private long? _knownRunningJobId;

        /// <summary>Stored evaluations of the selected job that ran a backtest - equals its runs once it is done.</summary>
        private int _storedRuns;

        [Inject]
        private OptimizationService Optimizer { get; set; } = null!;

        [Inject]
        private BotStore Store { get; set; } = null!;

        [Inject]
        private IDialogService DialogService { get; set; } = null!;

        [Inject]
        private ISnackbar Snackbar { get; set; } = null!;

        /// <summary>A backtest is running - saving and comparing need one.</summary>
        [Parameter]
        public bool Busy { get; set; }

        [Parameter]
        public EventCallback<DcaBotConfig> ApplyRequested { get; set; }

        [Parameter]
        public EventCallback<CandidateSelection> SaveRequested { get; set; }

        [Parameter]
        public EventCallback<CandidateSelection> CompareRequested { get; set; }

        [Parameter]
        public EventCallback<StoredBacktestRun> RunShowRequested { get; set; }

        private StoredOptimizationJob? SelectedJob => _jobs.FirstOrDefault(j => j.Id == _selectedJobId);

        /// <summary>The service's job while it belongs to the selected one (or still loads its data).</summary>
        private OptimizationRunState? ShownRunState => Optimizer.Current is { } state && (state.JobId == null || state.JobId == _selectedJobId)
                                                       && (state.Status == OptimizationJobStatus.Running || state.JobId == _selectedJobId)
            ? state
            : null;

        private bool IsSelectedRunning => Optimizer.Current is { Status: OptimizationJobStatus.Running } state && (state.JobId == null || state.JobId == _selectedJobId);

        protected override async Task OnInitializedAsync()
        {
            Optimizer.Changed += OnOptimizerChanged;
            Optimizer.JobFinished += OnJobFinished;
            _knownRunningJobId = Optimizer.Current?.JobId;
            await LoadJobsAsync(Optimizer.Current?.JobId);
        }

        private async Task LoadJobsAsync(long? select = null)
        {
            _jobs = await Store.GetOptimizationJobsAsync();
            if (select is { } id && _jobs.Any(j => j.Id == id))
            {
                _selectedJobId = id;
            }
            else if (_jobs.All(j => j.Id != _selectedJobId))
            {
                _selectedJobId = _jobs.FirstOrDefault()?.Id ?? 0;
            }

            await LoadRankingAsync();
        }

        private async Task LoadRankingAsync()
        {
            _refreshing = true;
            try
            {
                _ranking = _selectedJobId > 0 ? await Store.GetOptimizationRankingAsync(_selectedJobId, RankingSize) : [];
                _storedRuns = _selectedJobId > 0 ? await Store.CountOptimizationRunsAsync(_selectedJobId) : 0;
                _selected.IntersectWith(_ranking.Select(c => c.Id));
                _lastRankingRefresh = DateTime.UtcNow;
            }
            finally
            {
                _refreshing = false;
            }

            StateHasChanged();
        }

        private void OnOptimizerChanged() => _ = InvokeAsync(async () =>
        {
            var state = Optimizer.Current;
            if (state?.JobId is { } jobId && jobId != _knownRunningJobId)
            {
                // A new job got its id - show it.
                _knownRunningJobId = jobId;
                await LoadJobsAsync(jobId);
                return;
            }

            if (state?.JobId == _selectedJobId && state.Status == OptimizationJobStatus.Running && !_refreshing
                && DateTime.UtcNow - _lastRankingRefresh > RankingRefreshInterval)
            {
                await LoadRankingAsync();
                return;
            }

            StateHasChanged();
        });

        private void OnJobFinished(long jobId) => _ = InvokeAsync(() => LoadJobsAsync(_selectedJobId == jobId ? jobId : null));

        private async Task SelectJobAsync(long jobId)
        {
            _selectedJobId = jobId;
            _selected.Clear();
            await LoadRankingAsync();
        }

        private void Toggle(long candidateId, bool selected)
        {
            if (selected)
            {
                _selected.Add(candidateId);
            }
            else
            {
                _selected.Remove(candidateId);
            }
        }

        private async Task SaveAsync(StoredOptimizationJob job, StoredOptimizationCandidate candidate)
        {
            await SaveRequested.InvokeAsync(new CandidateSelection(job, [candidate]));
            await LoadRankingAsync();
        }

        private async Task CompareAsync()
        {
            if (SelectedJob is not { } job)
            {
                return;
            }

            await CompareRequested.InvokeAsync(new CandidateSelection(job, _ranking.Where(c => _selected.Contains(c.Id)).ToList()));
            await LoadRankingAsync();
        }

        private async Task ShowRunAsync(long runId)
        {
            if (await Store.GetRunAsync(runId) is { } run)
            {
                await RunShowRequested.InvokeAsync(run);
            }
            else
            {
                Snackbar.Add("Der gespeicherte Backtest wurde inzwischen gelöscht.", Severity.Warning);
            }
        }

        private async Task DeleteAsync()
        {
            if (SelectedJob is not { } job)
            {
                return;
            }

            if (await DialogService.ShowMessageBox("Optimierung löschen",
                    $"„{job.Name}“ mit allen {job.Evaluations:N0} Auswertungen löschen? Daraus gespeicherte Backtests bleiben erhalten.",
                    yesText: "Löschen", cancelText: "Abbrechen") == true)
            {
                await Store.DeleteOptimizationJobAsync(job.Id);
                _selectedJobId = 0;
                await LoadJobsAsync();
            }
        }

        /// <summary>JSONL + CSV + schema description into Downloads (PLAN §8.1) - one job or all.</summary>
        private async Task ExportAsync(long? jobId)
        {
            _exporting = true;
            try
            {
                var rows = await Store.GetOptimizationExportRowsAsync(jobId);
                if (rows.Count == 0)
                {
                    Snackbar.Add("Keine Auswertungen zum Exportieren.", Severity.Info);
                    return;
                }

                var scope = jobId is { } id ? $"Job {id}" : $"alle Jobs ({rows.Select(r => r.Job.Id).Distinct().Count()})";
                var separator = CsvSeparator();
                var (jsonl, csv, schema) = await Task.Run(() =>
                    (OptimizationExport.ToJsonl(rows), OptimizationExport.ToCsv(rows, separator), OptimizationExport.SchemaJson(DateTime.UtcNow, scope, separator)));
                var folder = DeviceInfo.Current.Platform == DevicePlatform.WinUI
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
                    : FileSystem.Current.CacheDirectory;
                var baseName = $"CoinMonster-Optimierung-{(jobId is { } n ? n.ToString(BotFormat.Culture) : "alle")}-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
                var csvPath = Path.Combine(folder, baseName + ".csv");
                // BOM: spreadsheet programs only read UTF-8 (umlauts) with it.
                await File.WriteAllTextAsync(csvPath, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                await File.WriteAllTextAsync(Path.Combine(folder, baseName + ".jsonl"), jsonl, new UTF8Encoding(false));
                await File.WriteAllTextAsync(Path.Combine(folder, baseName + ".schema.json"), schema, new UTF8Encoding(false));

                Snackbar.Add($"{rows.Count:N0} Auswertungen exportiert nach {Path.Combine(folder, baseName)}.csv / .jsonl / .schema.json", Severity.Success, config =>
                {
                    config.Action = "CSV öffnen";
                    config.ActionColor = MudBlazor.Color.Info;
                    config.VisibleStateDuration = 10_000;
                    config.OnClick = _ => Launcher.Default.OpenAsync(new OpenFileRequest("Optimierung", new ReadOnlyFile(csvPath)));
                });
            }
            catch (Exception ex)
            {
                Snackbar.Add($"Export fehlgeschlagen: {ex.Message}", Severity.Error);
            }
            finally
            {
                _exporting = false;
            }
        }

        /// <summary>The system's list separator - the one a spreadsheet program splits a double-clicked CSV by (seen live:
        /// an en-US Excel put a ';' file into one column). ',' if it is unusable; decimals always have a point.</summary>
        private static char CsvSeparator()
            => System.Globalization.CultureInfo.CurrentCulture.TextInfo.ListSeparator is { Length: 1 } list && list[0] is not ('.' or '"')
                ? list[0]
                : OptimizationExport.DefaultCsvSeparator;

        // ------------------------------------------------------------------ formatting

        private string JobLabel(long id)
            => _jobs.FirstOrDefault(j => j.Id == id) is { } job ? $"#{job.Id} {job.Name} · {BotFormat.Time(job.CreatedAt)}" : string.Empty;

        private static string StatusLabel(StoredOptimizationJob job) => job.Status switch
        {
            OptimizationJobStatus.Running => "läuft",
            OptimizationJobStatus.Completed => "fertig",
            OptimizationJobStatus.Cancelled => "abgebrochen",
            OptimizationJobStatus.Interrupted => "unterbrochen (App beendet)",
            _ => "fehlgeschlagen"
        };

        private static string StatusClass(StoredOptimizationJob job) => job.Status switch
        {
            OptimizationJobStatus.Running => "opt-status opt-status-running",
            OptimizationJobStatus.Completed => "opt-status opt-status-done",
            OptimizationJobStatus.Failed => "opt-status opt-status-failed",
            _ => "opt-status"
        };

        private static string GoalLabel(OptimizationGoal goal) => goal switch
        {
            OptimizationGoal.MaxProfit => "max. Gewinn",
            OptimizationGoal.MinDrawdown => "min. Drawdown",
            _ => "Ausgewogen"
        };

        private static string LimitsLabel(StoredOptimizationJob job)
        {
            var limits = job.Limits;
            var parts = new List<string>();
            if (job.Goal == OptimizationGoal.MinDrawdown)
            {
                parts.Add($"Rendite ≥ {BotFormat.Percent(limits.MinNetProfitPct)} %");
            }

            if (limits.MaxDrawdownPct is { } drawdown)
            {
                parts.Add($"Drawdown ≤ {BotFormat.Percent(drawdown)} %");
            }

            if (limits.MinLiquidationDistancePct is { } distance)
            {
                parts.Add($"Abstand Liquidation ≥ {BotFormat.Percent(distance)} %");
            }

            parts.Add($"≥ {limits.MinCycles} Zyklen");
            return " · Grenzen: " + string.Join(", ", parts);
        }

        private static string DataLabel(StoredOptimizationJob job)
            => BacktestDataStore.ArchiveExchangeOf(job.DataExchange) is { } archive ? $"{archive} {job.DataSymbol} (Archiv)" : $"{job.DataExchange} {job.DataSymbol}";

        private static string Score(decimal? score) => score?.ToString("0.##", BotFormat.Culture) ?? "–";

        private static string ProfitClass(decimal value) => value >= 0 ? "opt-profit" : "opt-loss";

        /// <summary>"8 MOs · Abdeckung 12 % · TP 1.2 % · SL aus" - the key settings of a candidate.</summary>
        private static string ConfigSummary(DcaBotConfig config)
        {
            var averaging = config.Averaging;
            var ladder = averaging.Count == 0
                ? "keine MOs"
                : $"{averaging.Count} MOs · Abdeckung {BotFormat.Percent(Math.Round(DcaLadder.CoveragePct(averaging.StepPct, averaging.StepMultiplier, averaging.Count), 1))} %";
            var takeProfit = config.TakeProfit.Mode == TakeProfitMode.Trailing
                ? $"Trailing {BotFormat.Percent(config.TakeProfit.TrailingActivationPct ?? 0)}/{BotFormat.Percent(config.TakeProfit.TrailingDeviationPct ?? 0)} %"
                : $"TP {BotFormat.Percent(config.TakeProfit.Pct)} %";
            var stopLoss = config.StopLoss.Enabled ? $"SL {BotFormat.Percent(config.StopLoss.Pct)} %" : "SL aus";
            return $"{ladder} · {takeProfit} · {stopLoss}";
        }

        private static string ChangesSummary(IReadOnlyList<ParameterChange> changes)
        {
            var shown = changes.Take(2).Select(c => $"{ShortName(c.Dimension)} {FormatValue(c.Dimension, c.From)}→{FormatValue(c.Dimension, c.To)}");
            return string.Join(", ", shown) + (changes.Count > 2 ? $" +{changes.Count - 2}" : string.Empty);
        }

        private static string ShortName(SearchDimension dimension) => dimension.Path switch
        {
            DcaParameterCatalog.BaseSharePath => "Basis",
            DcaParameterCatalog.CoveragePath => "Abdeckung",
            "averaging.count" => "MOs",
            "averaging.stepMultiplier" => "Schritt×",
            "averaging.amountMultiplier" => "Betrag×",
            "averaging.maxActive" => "aktiv",
            "takeProfit.mode" => "TP-Modus",
            "takeProfit.pct" => "TP",
            "takeProfit.trailingActivationPct" => "Auslöser",
            "takeProfit.trailingDeviationPct" => "Abweichung",
            "stopLoss.enabled" => "SL",
            "stopLoss.pct" => "SL",
            "cycleCooldownSeconds" => "Wartezeit",
            _ when dimension.Path.StartsWith("risk.pumpDump", StringComparison.Ordinal) => "Pump/Dump",
            _ => dimension.Descriptor.DisplayName
        };

        private static string FormatValue(SearchDimension dimension, object? value) => value switch
        {
            null => "–",
            bool b => b ? "an" : "aus",
            TakeProfitMode mode => mode == TakeProfitMode.Trailing ? "Trailing" : "Regulär",
            decimal d => BotFormat.Percent(d) + (dimension.Descriptor.Unit is { } unit ? (unit == "%" ? " %" : " " + unit) : string.Empty),
            _ => value.ToString() ?? "–"
        };

        public void Dispose()
        {
            Optimizer.Changed -= OnOptimizerChanged;
            Optimizer.JobFinished -= OnJobFinished;
        }
    }
}
