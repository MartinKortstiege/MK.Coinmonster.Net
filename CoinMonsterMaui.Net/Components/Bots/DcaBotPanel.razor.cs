using CoinMonsterMaui.Net.Services.Bots;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace CoinMonsterMaui.Net.Components.Bots
{
    public partial class DcaBotPanel
    {
        private const string HelpUrl = "https://bitsgap.com/de/helpdesk/article/18014869918108-Was-ist-der-DCA-Futures-Bot";
        private const decimal FallbackMaxLeverage = 125m;

        private static readonly IReadOnlyList<(TradeDirection Value, string Label)> Directions = [(TradeDirection.Long, "Long"), (TradeDirection.Short, "Short")];
        private static readonly BacktestSettings DefaultAssumptions = new();

        private enum Section
        {
            None,
            BotSettings,
            EntryConditions,
            TpSl,
            Dynamics,
            Risk
        }

        private bool _manualOpen;
        private Section _openSection = Section.None;
        private bool _leverageOpen;
        private bool _capitalEditing;
        private int _symbolFieldKey;

        [Parameter, EditorRequired]
        public DcaConfigEditor Editor { get; set; } = null!;

        /// <summary>Exchanges with USDT perpetuals (IPerpMarketDataSource.SupportedExchanges).</summary>
        [Parameter]
        public IReadOnlyList<string> Exchanges { get; set; } = [];

        /// <summary>The perpetuals of the current exchange, for "Währungspaar".</summary>
        [Parameter]
        public IReadOnlyList<PerpSymbolInfo> Symbols { get; set; } = [];

        /// <summary>Price/rules are being loaded for the current pair.</summary>
        [Parameter]
        public bool Loading { get; set; }

        /// <summary>German reason why the chart's pair can't be used ("… nicht als Perpetual verfügbar").</summary>
        [Parameter]
        public string? MarketError { get; set; }

        [Parameter]
        public BacktestPeriod Period { get; set; } = BacktestPeriod.Default;

        [Parameter]
        public EventCallback<BacktestPeriod> PeriodChanged { get; set; }

        /// <summary>Where a backtest of the pair reads its candles (D2: Binance's archive), null while loading or when
        /// there is none.</summary>
        [Parameter]
        public BacktestDataSource? DataSource { get; set; }

        /// <summary>German reason why the pair can't be backtested (no Binance counterpart, …) - disables "Backtest".</summary>
        [Parameter]
        public string? DataSourceError { get; set; }

        /// <summary>After every editor change - deliberately a plain Action, not an EventCallback: the host only
        /// redraws the chart overlay and must not re-render the whole chart page on every keystroke.</summary>
        [Parameter]
        public Action? EditorChanged { get; set; }

        [Parameter]
        public EventCallback<string> ExchangeSelected { get; set; }

        [Parameter]
        public EventCallback<PerpSymbolInfo> SymbolSelected { get; set; }

        [Parameter]
        public EventCallback<decimal> AvailableCapitalChanged { get; set; }

        [Parameter]
        public EventCallback Close { get; set; }

        /// <summary>A backtest is running (footer shows progress and "Abbrechen").</summary>
        [Parameter]
        public bool Running { get; set; }

        [Parameter]
        public BacktestProgress? Progress { get; set; }

        /// <summary>Name of the saved configuration loaded into the panel, if any.</summary>
        [Parameter]
        public string? SavedName { get; set; }

        [Parameter]
        public EventCallback RunRequested { get; set; }

        [Parameter]
        public EventCallback CancelRequested { get; set; }

        [Parameter]
        public EventCallback SaveRequested { get; set; }

        /// <summary>Backtest assumptions (footer, "Tune" button) - not part of the configuration.</summary>
        [Parameter]
        public BacktestSettings Assumptions { get; set; } = DefaultAssumptions;

        [Parameter]
        public EventCallback<BacktestSettings> AssumptionsChanged { get; set; }

        /// <summary>Mobile: the panel replaces the chart instead of sitting next to it.</summary>
        [Parameter]
        public bool FullWidth { get; set; }

        /// <summary>The footer's "Optimieren" (O3, desktop only).</summary>
        [Parameter]
        public bool ShowOptimize { get; set; }

        [Parameter]
        public bool Optimizing { get; set; }

        [Parameter]
        public EventCallback OptimizeRequested { get; set; }

        private PerpSymbolInfo? SelectedSymbol => Symbols.FirstOrDefault(s => s.Symbol == Editor.Config.Symbol);

        private decimal MaxLeverage => Editor.Market?.Rules.MaxLeverage ?? FallbackMaxLeverage;

        private IReadOnlyList<(string Message, IReadOnlyList<ConfigFix> Fixes)> ErrorMessages
        {
            get
            {
                var list = new List<(string, IReadOnlyList<ConfigFix>)>();
                if (MarketError != null)
                {
                    list.Add((MarketError, []));
                }

                if (Editor.Evaluation is { } evaluation)
                {
                    list.AddRange(evaluation.Issues.Where(i => i.Severity == ValidationSeverity.Error).Select(i => (i.Message, i.Fixes)));
                }

                // Also here, not only in the assumptions card: it may be closed while its error blocks the backtest.
                list.AddRange(AssumptionIssues.Select(i => ($"Backtest-Annahmen: {i.Message}", (IReadOnlyList<ConfigFix>)[])));
                return list;
            }
        }

        private IReadOnlyList<AssumptionIssue> AssumptionIssues => BacktestAssumptions.Validate(Assumptions, Editor.Config);

        private IReadOnlyList<ValidationIssue> Warnings
            => Editor.Evaluation?.Issues.Where(i => i.Severity == ValidationSeverity.Warning).ToList() ?? [];

        private PanelStatus Status => Loading
            ? PanelStatus.Loading
            : MarketError != null || Editor.Market == null
                ? PanelStatus.NotAvailable
                : Editor.IsFeasible && AssumptionIssues.Count == 0 ? PanelStatus.Feasible : PanelStatus.ConfigError;

        private static string MarginModeLabel(MarginMode mode) => mode == MarginMode.Cross ? "Cross" : "Isolated";

        private string SectionClass(Section section) => _openSection == section ? "dca-section dca-section-open" : "dca-section";

        private string Chevron(Section section) => _openSection == section ? Icons.Material.Filled.ArrowDropDown : Icons.Material.Filled.ArrowRight;

        private void Toggle(Section section) => _openSection = _openSection == section ? Section.None : section;

        /// <summary>Pairs whose base asset starts with the text come first ("SOL" → SOLUSDT before RESOLVUSDT).</summary>
        private Task<IEnumerable<PerpSymbolInfo>> SearchSymbolsAsync(string? text, CancellationToken ct)
        {
            var search = text?.Trim() ?? string.Empty;
            var matches = Symbols
                .Where(s => search.Length == 0 || s.Symbol.Contains(search, StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => s.BaseAsset.StartsWith(search, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(s => s.Symbol, StringComparer.Ordinal);
            return Task.FromResult(matches.AsEnumerable());
        }

        private void OnSymbolListOpenChanged(bool open)
        {
            if (!open)
            {
                _symbolFieldKey++;
            }
        }

        private Task OnSymbolSelectedAsync(PerpSymbolInfo? symbol)
            => symbol == null || symbol.Symbol == Editor.Config.Symbol ? Task.CompletedTask : SymbolSelected.InvokeAsync(symbol);

        private Task OnChangedAsync()
        {
            EditorChanged?.Invoke();
            return Task.CompletedTask;
        }

        private Task SetDirectionAsync(TradeDirection direction)
        {
            Editor.SetDirection(direction);
            return OnChangedAsync();
        }

        private Task SetMarginModeAsync(MarginMode mode)
        {
            Editor.SetMarginMode(mode);
            return OnChangedAsync();
        }

        private Task SetLeverageAsync(decimal leverage)
        {
            Editor.SetNumber("leverage", leverage);
            return OnChangedAsync();
        }

        private Task SetInitialMarginAsync(decimal margin)
        {
            Editor.SetInitialMargin(margin);
            return OnChangedAsync();
        }

        private Task SetMarginPercentAsync(decimal percent)
        {
            if (Editor.AvailableCapital is > 0)
            {
                Editor.SetMarginPercent(percent);
            }

            return OnChangedAsync();
        }

        private Task ApplyPresetAsync(string key)
        {
            Editor.ApplyPreset(key);
            return OnChangedAsync();
        }

        private Task UndoPresetAsync()
        {
            Editor.UndoPreset();
            return OnChangedAsync();
        }

        private Task ApplyFixAsync(ConfigFix fix)
        {
            Editor.ApplyFix(fix);
            return OnChangedAsync();
        }

        private async Task SetAvailableCapitalAsync(decimal capital)
        {
            _capitalEditing = false;
            await AvailableCapitalChanged.InvokeAsync(Math.Max(0m, Math.Round(capital, 2, MidpointRounding.AwayFromZero)));
        }
    }
}
