using CoinMonsterMaui.Net.Data;
using CoinMonsterMaui.Net.Services.Bots;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace CoinMonsterMaui.Net.Components.Bots
{
    public enum BotListTab
    {
        Result,
        Configs,
        Runs,
        Optimization
    }

    /// <summary>
    /// Lists and manages saved configurations and backtest runs itself (BotStore); only what concerns the rest of the
    /// page - loading into the panel, showing a run in chart and result tab - goes out as events.
    /// </summary>
    public partial class BotListPanel : IDisposable
    {
        private IReadOnlyList<StoredBotConfig> _configs = [];
        private IReadOnlyList<StoredBacktestRun> _runs = [];

        private const string AllVariants = "Alle";

        /// <summary>DCA-16: "Alle", "Statisch" or "Dynamisch".</summary>
        private string _variantFilter = AllVariants;

        private IEnumerable<StoredBacktestRun> VisibleRuns => _variantFilter switch
        {
            "Statisch" => _runs.Where(r => !DcaDynamics.IsDynamic(r.Config)),
            "Dynamisch" => _runs.Where(r => DcaDynamics.IsDynamic(r.Config)),
            _ => _runs
        };
        private readonly HashSet<long> _selectedRuns = [];
        private readonly Dictionary<long, string> _configStatus = [];

        [Inject]
        private BotStore Store { get; set; } = null!;

        [Inject]
        private BacktestService Backtests { get; set; } = null!;

        [Inject]
        private BacktestDataStore DataStore { get; set; } = null!;

        [Inject]
        private IDialogService DialogService { get; set; } = null!;

        [Inject]
        private ISnackbar Snackbar { get; set; } = null!;

        [Parameter]
        public BotListTab ActiveTab { get; set; } = BotListTab.Configs;

        [Parameter]
        public EventCallback<BotListTab> ActiveTabChanged { get; set; }

        [Parameter]
        public StoredBacktestRun? ShownRun { get; set; }

        [Parameter]
        public BacktestResult? ShownResult { get; set; }

        [Parameter]
        public bool ShownFromStore { get; set; }

        [Parameter]
        public long? LoadedConfigId { get; set; }

        [Parameter]
        public bool PanelOpen { get; set; }

        [Parameter]
        public EventCallback OpenPanel { get; set; }

        [Parameter]
        public EventCallback<StoredBotConfig> ConfigLoadRequested { get; set; }

        [Parameter]
        public EventCallback<StoredBacktestRun> RunShowRequested { get; set; }

        [Parameter]
        public EventCallback<StoredBacktestRun> RunConfigLoadRequested { get; set; }

        [Parameter]
        public EventCallback<CycleSummary> CycleSelected { get; set; }

        /// <summary>The "Optimierung" tab (O3) - desktop only.</summary>
        [Parameter]
        public bool ShowOptimization { get; set; }

        /// <summary>A backtest is running (the optimization tab can't start another one).</summary>
        [Parameter]
        public bool BacktestRunning { get; set; }

        [Parameter]
        public EventCallback<DcaBotConfig> CandidateApplyRequested { get; set; }

        [Parameter]
        public EventCallback<CandidateSelection> CandidateSaveRequested { get; set; }

        [Parameter]
        public EventCallback<CandidateSelection> CandidateCompareRequested { get; set; }

        [Inject]
        private OptimizationService Optimizer { get; set; } = null!;

        protected override async Task OnInitializedAsync()
        {
            Backtests.RunCompleted += OnRunCompleted;
            Optimizer.Changed += OnOptimizerChanged;
            await RefreshAsync();
        }

        /// <summary>Only the tab header's percentage - throttled to whole percents by the render diff anyway.</summary>
        private void OnOptimizerChanged() => _ = InvokeAsync(StateHasChanged);

        /// <summary>Reloads both lists (after saving in the panel, a finished run, ...).</summary>
        public async Task RefreshAsync()
        {
            _configs = await Store.GetConfigsAsync();
            _runs = await Store.GetRunsAsync();
            _selectedRuns.IntersectWith(_runs.Select(r => r.Id));
            StateHasChanged();
            _ = UpdateConfigStatusAsync(_configs);
        }

        private void OnRunCompleted(StoredBacktestRun run) => _ = InvokeAsync(RefreshAsync);

        private string TabClass(BotListTab tab) => tab == ActiveTab ? "botlist-tab botlist-tab-active" : "botlist-tab";

        private Task SelectTabAsync(BotListTab tab) => ActiveTabChanged.InvokeAsync(tab);

        /// <summary>A configuration's figures come from its latest run - matched by config hash, so a run made from an
        /// unsaved but identical configuration counts too.</summary>
        private StoredBacktestRun? LatestRun(StoredBotConfig config) => _runs.FirstOrDefault(r => r.ConfigHash == config.ConfigHash);

        private string StatusOf(StoredBotConfig config) => _configStatus.GetValueOrDefault(config.Id, "…");

        /// <summary>"Durchführbar" / "Fehler" (DCA-7 AK 2): validated against the symbol's rules and its last stored
        /// price - no exchange request for prices; rules come from the 24 h cache of the data store.</summary>
        private async Task UpdateConfigStatusAsync(IReadOnlyList<StoredBotConfig> configs)
        {
            foreach (var config in configs)
            {
                string status;
                try
                {
                    var price = await DataStore.GetLastCloseAsync(config.Config.Exchange, config.Config.Symbol);
                    var rules = (await DataStore.GetSymbolInfoAsync(config.Config.Exchange, config.Config.Symbol)).Rules;
                    status = price is { } p
                        ? DcaConfigValidator.Evaluate(config.Config, p, rules, BacktestService.ValidationContext).IsFeasible ? "Durchführbar" : "Fehler"
                        : "–";
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[BotListPanel] status {config.Name}: {ex.Message}");
                    status = "–";
                }

                _configStatus[config.Id] = status;
            }

            await InvokeAsync(StateHasChanged);
        }

        private void ToggleRun(long id, bool selected)
        {
            if (selected)
            {
                _selectedRuns.Add(id);
            }
            else
            {
                _selectedRuns.Remove(id);
            }
        }

        // ------------------------------------------------------------------ configurations

        private async Task RenameConfigAsync(StoredBotConfig config)
        {
            if (await AskNameAsync("Konfiguration umbenennen", config.Name) is { } name)
            {
                await Store.RenameConfigAsync(config.Id, name);
                await RefreshAsync();
            }
        }

        private async Task DuplicateConfigAsync(StoredBotConfig config)
        {
            await Store.DuplicateConfigAsync(config.Id);
            await RefreshAsync();
        }

        private async Task DeleteConfigAsync(StoredBotConfig config)
        {
            if (await DialogService.ShowMessageBox("Konfiguration löschen", $"„{config.Name}“ löschen? Ihre Backtest-Läufe bleiben erhalten.",
                    yesText: "Löschen", cancelText: "Abbrechen") == true)
            {
                await Store.DeleteConfigAsync(config.Id);
                await RefreshAsync();
            }
        }

        /// <summary>Windows: into the Downloads folder; elsewhere via the share sheet.</summary>
        private async Task ExportAsync(StoredBotConfig config)
        {
            var json = DcaConfigExport.Write(config.Name, config.Config, config.Note, DateTime.UtcNow);
            var fileName = string.Concat(config.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".dca.json";
            try
            {
                if (DeviceInfo.Current.Platform == DevicePlatform.WinUI)
                {
                    var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", fileName);
                    await File.WriteAllTextAsync(path, json);
                    Snackbar.Add($"Exportiert nach {path}", Severity.Success);
                }
                else
                {
                    var path = Path.Combine(FileSystem.Current.CacheDirectory, fileName);
                    await File.WriteAllTextAsync(path, json);
                    await Share.Default.RequestAsync(new ShareFileRequest(config.Name, new ShareFile(path)));
                }
            }
            catch (Exception ex)
            {
                Snackbar.Add($"Export fehlgeschlagen: {ex.Message}", Severity.Error);
            }
        }

        private async Task ImportAsync()
        {
            try
            {
                var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "DCA-Konfiguration importieren" });
                if (file == null)
                {
                    return;
                }

                using var stream = await file.OpenReadAsync();
                using var reader = new StreamReader(stream);
                var (name, config, note) = DcaConfigExport.Read(await reader.ReadToEndAsync());
                var stored = await Store.InsertConfigAsync(name, config, note);
                await RefreshAsync();
                Snackbar.Add($"„{stored.Name}“ importiert.", Severity.Success);
            }
            catch (FormatException ex)
            {
                Snackbar.Add(ex.Message, Severity.Error);
            }
            catch (Exception ex)
            {
                Snackbar.Add($"Import fehlgeschlagen: {ex.Message}", Severity.Error);
            }
        }

        // ------------------------------------------------------------------ runs

        private async Task RenameRunAsync(StoredBacktestRun run)
        {
            if (await AskNameAsync("Backtest umbenennen", run.Name) is { } name)
            {
                await Store.RenameRunAsync(run.Id, name);
                await RefreshAsync();
            }
        }

        private async Task DeleteRunAsync(StoredBacktestRun run)
        {
            if (await DialogService.ShowMessageBox("Backtest löschen", $"Backtest „{run.Name}“ ({BotFormat.Period(run.From, run.To)}) löschen?",
                    yesText: "Löschen", cancelText: "Abbrechen") == true)
            {
                await Store.DeleteRunAsync(run.Id);
                _selectedRuns.Remove(run.Id);
                await RefreshAsync();
            }
        }

        private async Task CompareAsync()
        {
            var runs = _runs.Where(r => _selectedRuns.Contains(r.Id)).ToList();
            var parameters = new DialogParameters<BacktestCompareDialog> { { d => d.Runs, runs } };
            await DialogService.ShowAsync<BacktestCompareDialog>("Backtests vergleichen", parameters,
                new DialogOptions { MaxWidth = MaxWidth.ExtraLarge, FullWidth = true, CloseButton = true, CloseOnEscapeKey = true });
        }

        private Task ManageDataAsync()
            => DialogService.ShowAsync<DataManagementDialog>("Kursdaten verwalten", new DialogOptions { MaxWidth = MaxWidth.Large, FullWidth = true, CloseButton = true, CloseOnEscapeKey = true });

        private async Task<string?> AskNameAsync(string title, string current)
        {
            var parameters = new DialogParameters<NameDialog> { { d => d.Title, title }, { d => d.Name, current } };
            var dialog = await DialogService.ShowAsync<NameDialog>(title, parameters, new DialogOptions { CloseOnEscapeKey = true });
            var result = await dialog.Result;
            return result is { Canceled: false, Data: NameDialog.NameResult named } ? named.Name : null;
        }

        public void Dispose()
        {
            Backtests.RunCompleted -= OnRunCompleted;
            Optimizer.Changed -= OnOptimizerChanged;
        }
    }
}
