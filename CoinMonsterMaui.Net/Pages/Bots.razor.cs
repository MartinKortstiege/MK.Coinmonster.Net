using CoinMonsterMaui.Net.Components.Bots;
using CoinMonsterMaui.Net.Data;
using CoinMonsterMaui.Net.Services.Bots;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Market;
using CryptoManager.Net.Bots.Optimization;
using CryptoManager.Net.Charts;
using CryptoManager.Net.Charts.Abstractions;
using Microsoft.JSInterop;
using MudBlazor;

namespace CoinMonsterMaui.Net.Pages
{
    /// <summary>
    /// Owns the editor and couples panel and chart in both directions (decided 2026-10-23, ARCHITEKTUR §12.1): a pair
    /// picked in the chart (toolbar/watchlist) arrives via SymbolChanged and loads the panel's market; a pair picked in
    /// the panel switches the chart via SelectSymbolAsync (which deliberately doesn't raise SymbolChanged again).
    /// The chart keeps speaking watchlist ids ("Bybit-BTC-USDT"), the editor the exchange's perpetual ("BTCUSDT").
    /// Since P7 it also runs backtests and shows their results (bot list tab "Ergebnis" + chart overlay).
    /// </summary>
    public partial class Bots
    {
        private const double MinListHeightPx = 120;
        private const double MaxListHeightPx = 700;
        private static readonly TimeSpan PricePollInterval = TimeSpan.FromSeconds(5);
        private static readonly IReadOnlyList<(bool Value, string Label)> MobileViews = [(false, "Chart"), (true, "Bot")];

        private readonly string _listHandleId = $"bots-list-handle-{Guid.NewGuid():N}";
        private readonly string _listContainerId = $"bots-list-{Guid.NewGuid():N}";

        private TradingChartPage? _chart;
        private BotListPanel? _botList;
        private DcaConfigEditor _editor = null!;
        private string? _chartSymbol;
        private PerpResolution? _resolution;
        private string? _priceError;
        private bool _loadingMarket;
        private IReadOnlyList<string> _exchanges = [];
        private IReadOnlyList<PerpSymbolInfo> _symbols = [];
        private string? _symbolsExchange;
        private int _marketLoadVersion;
        private BacktestPeriod _period = BacktestPeriod.Default;

        /// <summary>Where a backtest of the panel's pair reads its candles (D2: Binance's archive) and how far they reach -
        /// its end is "now" for the backtest period. Null while loading or when there is none (<see cref="_dataSourceError"/>).</summary>
        private BacktestDataSource? _dataSource;
        private string? _dataSourceError;

        /// <summary>The perpetual whose candles the chart shows while a result computed on them is shown (D2: Binance for
        /// a Bybit pair); null = the pair's own exchange.</summary>
        private PerpSymbolInfo? _chartCandleSource;
        private BacktestSettings _assumptions = new();
        private bool _panelOpen = true;
        private bool _mobileShowPanel;
        private Breakpoint _breakpoint = Breakpoint.Lg;
        private PeriodicTimer? _priceTimer;
        private IJSObjectReference? _interop;
        private DotNetObjectReference<Bots>? _dotNetRef;

        // Backtest state
        private bool _running;
        private BacktestProgress? _progress;
        private CancellationTokenSource? _runCts;
        private BotListTab _listTab = BotListTab.Configs;
        private StoredBacktestRun? _shownRun;
        private BacktestResult? _shownResult;
        private bool _shownFromStore;

        /// <summary>The run drawn in the chart, as long as the overlay shows a result instead of the preview.</summary>
        private StoredBacktestRun? _resultOverlayRun;

        /// <summary>DCA-21: the levels last loaded for the preview, by pair, families and swing size.</summary>
        private (string Key, MarketContext? Context)? _levelContext;

        private string? _levelContextLoading;

        /// <summary>The preview's levels for a configuration with the level TP: loaded once per pair, families, swing size and
        /// hour in the background (the archive's last candle), then the overlay is drawn again.</summary>
        private LevelPreview? LevelPreviewFor(DcaBotConfig config)
        {
            var levelTp = DcaDynamics.LevelTakeProfit(config);
            var levelSl = DcaDynamics.LevelStopLoss(config);
            if (levelTp == null && levelSl == null)
            {
                return null;
            }

            var key = $"{config.Exchange}|{config.Symbol}|{string.Join(",", BacktestService.LevelFeatures(config).Select(f => f.Name))}|{DateTime.UtcNow:yyyyMMddHH}";
            if (_levelContext is { } loaded && loaded.Key == key)
            {
                return new LevelPreview(levelTp, levelSl, loaded.Context);
            }

            if (_levelContextLoading != key)
            {
                _levelContextLoading = key;
                _ = LoadLevelContextAsync(config, key);
            }

            return new LevelPreview(levelTp, levelSl, null);
        }

        private async Task LoadLevelContextAsync(DcaBotConfig config, string key)
        {
            MarketContext? context = null;
            string? error = null;
            try
            {
                context = (await Backtests.GetLevelContextAsync(config))?.Context;
            }
            catch (MarketDataException ex)
            {
                error = ex.Message;
            }

            await InvokeAsync(() =>
            {
                if (error != null)
                {
                    Snackbar.Add($"Levels für die Vorschau nicht geladen: {error}", Severity.Warning);
                }

                if (_levelContextLoading == key)
                {
                    _levelContext = (key, context);
                    _levelContextLoading = null;
                    RedrawOverlay();
                }
            });
        }

        /// <summary>The saved configuration the panel was loaded from (or last saved as) - "Speichern" overwrites it.</summary>
        private StoredBotConfig? _loadedConfig;

        /// <summary>Right click on a candle: the backtest period from/to that candle (one instance - a new list on
        /// every render would be a changed chart parameter each time).</summary>
        private IReadOnlyList<ChartContextMenuItem> _candleMenu = [];

        private bool _optimizerWasRunning;

        /// <summary>Below Breakpoint.Sm panel and chart are switched instead of shown side by side (house convention,
        /// ARCHITEKTUR §7.4).</summary>
        private bool IsMobile => _breakpoint == Breakpoint.Xs;

        protected override void OnInitialized()
        {
            // Exchange/symbol are filled in as soon as the chart reports its pair (SymbolChanged fires once after the
            // chart chose its initial symbol).
            _editor = new DcaConfigEditor(DcaBotConfig.CreateDefault(string.Empty, string.Empty), market: null, AppConfig.BotBacktestCapital,
                BacktestService.ValidationContext);
            _assumptions = BacktestAssumptions.Normalize(AppConfig.BotBacktestSettings ?? new BacktestSettings());
            SyncAccountEquity();
            _candleMenu =
            [
                new ChartContextMenuItem("Bot Startzeitpunkt festlegen", Icons.Material.Filled.FirstPage,
                    candle => SetPeriodFromChartAsync(_period.WithStart(candle.OpenTime, _dataSource?.End ?? DateTime.UtcNow))),
                new ChartContextMenuItem("Bot Endzeitpunkt festlegen", Icons.Material.Filled.LastPage,
                    candle => SetPeriodFromChartAsync(_period.WithEnd(candle.CloseTime, _dataSource?.End ?? DateTime.UtcNow)))
            ];

            try
            {
                _exchanges = PerpSource.SupportedExchanges;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Bots] SupportedExchanges failed: {ex}");
            }

            _priceTimer = new PeriodicTimer(PricePollInterval);
            _ = PollPriceAsync(_priceTimer);

            // A job started before the page was (re)opened goes on - show it.
            _optimizerWasRunning = Optimizer.IsRunning;
            Optimizer.Changed += OnOptimizerChanged;
            if (_optimizerWasRunning)
            {
                _listTab = BotListTab.Optimization;
            }
        }

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (!firstRender)
            {
                return;
            }

            // Same drag-resize helper as the chart's watchlist info panel: the handle sits above the list, dragging up
            // grows it.
            _interop = await JsRuntime.InvokeAsync<IJSObjectReference>("import", "./_content/CryptoManager.Net.Charts/chartInterop.js");
            _dotNetRef = DotNetObjectReference.Create(this);
            await _interop.InvokeVoidAsync("setupRowResize", _listHandleId, _listContainerId, _dotNetRef, nameof(OnBotListResized), MinListHeightPx, MaxListHeightPx);
        }

        [JSInvokable]
        public Task OnBotListResized(double heightPx)
        {
            AppConfig.BotListHeightPx = Math.Clamp(heightPx, MinListHeightPx, MaxListHeightPx);
            _ = AppConfig.SaveAsync();
            return Task.CompletedTask;
        }

        private void OnBreakpointChanged(Breakpoint breakpoint)
        {
            _breakpoint = breakpoint;
            StateHasChanged();
        }

        // ================================================================== market (panel <-> chart)

        /// <summary>Chart → panel.</summary>
        private Task OnChartSymbolChangedAsync(string symbol) => LoadMarketAsync(symbol);

        /// <summary>Panel → chart.</summary>
        private async Task SelectPerpAsync(PerpSymbolInfo symbol)
        {
            var id = ChartId(symbol);
            if (string.Equals(id, _chartSymbol, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var load = LoadMarketAsync(id);
            if (_chart != null)
            {
                await _chart.SelectSymbolAsync(id);
            }

            await load;
        }

        /// <summary>Another exchange in the panel: same pair there if it exists, else BTC/USDT, else the first one.</summary>
        private async Task OnExchangeSelectedAsync(string exchange)
        {
            if (string.Equals(exchange, _editor.Config.Exchange, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            await LoadSymbolsAsync(exchange);
            var current = _resolution?.Symbol;
            var target = (current != null ? PerpSymbolResolver.Find(_symbols, current.BaseAsset, current.QuoteAsset) : null)
                         ?? PerpSymbolResolver.Find(_symbols, "BTC", "USDT")
                         ?? _symbols.FirstOrDefault();
            if (target != null)
            {
                await SelectPerpAsync(target);
            }
        }

        private async Task LoadMarketAsync(string watchlistId)
        {
            var version = ++_marketLoadVersion;
            _chartSymbol = watchlistId;
            _loadingMarket = true;
            _priceError = null;
            _dataSource = null;
            _dataSourceError = null;

            // A new pair loads its own exchange's candles (the chart reloads for the symbol switch anyway).
            _chartCandleSource = null;
            ChartData.SetCandleSource(watchlistId, null);
            Overlay.Clear();
            StateHasChanged();

            var resolution = await ChartData.ResolveAsync(watchlistId);
            if (version != _marketLoadVersion)
            {
                return;
            }

            _resolution = resolution;
            if (resolution.Symbol is { } perp)
            {
                decimal? price = null;
                try
                {
                    price = await ChartData.GetLastPriceAsync(perp);
                    _priceError = price == null ? $"Kein aktueller Preis für {perp.Symbol} verfügbar." : null;
                }
                catch (Exception ex)
                {
                    _priceError = $"Aktueller Preis von {perp.Exchange} konnte nicht geladen werden: {ex.Message}";
                }

                if (version != _marketLoadVersion)
                {
                    return;
                }

                _editor.SetMarket(perp.Exchange, perp.Symbol, price is { } p ? new DcaEditorMarket(p, perp.Rules) : null);
                await LoadSymbolsAsync(perp.Exchange);
            }
            else
            {
                var (exchange, baseAsset, quoteAsset) = TryParse(watchlistId);
                _editor.SetMarket(exchange, baseAsset + quoteAsset, null);
                await LoadSymbolsAsync(exchange);
            }

            if (version != _marketLoadVersion)
            {
                return;
            }

            _loadingMarket = false;
            RedrawOverlay();
            StateHasChanged();

            // In the background: the first check of a pair asks both exchanges for a day of hourly candles.
            if (resolution.Symbol is { } loaded)
            {
                _ = LoadDataSourceAsync(version, loaded.Exchange, loaded.Symbol);
            }
        }

        private async Task LoadDataSourceAsync(int version, string exchange, string symbol)
        {
            var (source, error) = await TryGetDataSourceAsync(exchange, symbol);
            await InvokeAsync(() =>
            {
                if (version != _marketLoadVersion)
                {
                    return;
                }

                _dataSource = source;
                _dataSourceError = error;
                StateHasChanged();
            });
        }

        private async Task LoadSymbolsAsync(string exchange)
        {
            if (string.Equals(exchange, _symbolsExchange, StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(exchange))
            {
                return;
            }

            try
            {
                _symbols = await DataStore.GetSymbolsAsync(exchange);
                _symbolsExchange = exchange;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Bots] symbols of {exchange} failed: {ex}");
                _symbols = [];
                _symbolsExchange = null;
            }
        }

        /// <summary>Switches the chart (and the panel's market) to the configuration's perpetual, if it isn't shown.</summary>
        private async Task ShowSymbolOfAsync(DcaBotConfig config)
        {
            if (string.Equals(config.Exchange, _editor.Config.Exchange, StringComparison.OrdinalIgnoreCase)
                && config.Symbol == _editor.Config.Symbol && _chartSymbol != null)
            {
                RedrawOverlay();
                return;
            }

            var perp = (await DataStore.GetSymbolsAsync(config.Exchange)).FirstOrDefault(s => s.Symbol == config.Symbol);
            if (perp == null)
            {
                Snackbar.Add($"{config.Symbol} ist auf {config.Exchange} nicht (mehr) als Perpetual verfügbar.", Severity.Warning);
                return;
            }

            await SelectPerpAsync(perp);
        }

        /// <summary>The preview follows the price (Bitsgap's ladder moves with the market until the bot starts).</summary>
        private async Task PollPriceAsync(PeriodicTimer timer)
        {
            while (await timer.WaitForNextTickAsync())
            {
                try
                {
                    if (_loadingMarket || _resolution?.Symbol is not { } perp || await ChartData.GetLastPriceAsync(perp) is not { } price)
                    {
                        continue;
                    }

                    await InvokeAsync(() =>
                    {
                        if (_resolution?.Symbol != perp || _editor.Market == null || _editor.Market.ReferencePrice == price)
                        {
                            return;
                        }

                        _editor.SetReferencePrice(price);
                        RedrawOverlay();
                        StateHasChanged();
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Bots] price poll failed: {ex.Message}");
                }
            }
        }

        // ================================================================== overlay

        /// <summary>A config change ends the result view in the chart - the levels no longer belong to what the panel
        /// shows (P7: "Umschalten Preview ↔ Result, sobald die Config geändert wird").</summary>
        private void OnEditorChanged()
        {
            _resultOverlayRun = null;
            SyncAccountEquity();
            RedrawOverlay();
        }

        private void OnAssumptionsChanged(BacktestSettings settings)
        {
            _assumptions = settings;
            AppConfig.BotBacktestSettings = settings;
            _ = AppConfig.SaveAsync();
            SyncAccountEquity();
            RedrawOverlay();
        }

        /// <summary>Cross liquidation in preview and V04 with the same account equity the backtest will use (P8 Nachtrag) -
        /// after every change of the assumptions and of the config (margin mode).</summary>
        private void SyncAccountEquity() => _editor.SetAccountEquity(BacktestAssumptions.CrossAccountEquity(_assumptions, _editor.Config));

        /// <summary>Result while one is shown for the chart's pair, otherwise the live preview of the panel.</summary>
        private void RedrawOverlay()
        {
            if (_chartSymbol == null || _loadingMarket)
            {
                return;
            }

            if (_resultOverlayRun is { } run && _shownResult != null && _shownRun?.Id == run.Id
                && string.Equals(run.Config.Exchange, _editor.Config.Exchange, StringComparison.OrdinalIgnoreCase) && run.Config.Symbol == _editor.Config.Symbol)
            {
                // Unconditionally: after a symbol switch the overlay was cleared; an unchanged result costs nothing,
                // the chart diffs it away (ChartOverlayDiff).
                Overlay.ShowResult(_chartSymbol, _shownResult, run.Config);
                return;
            }

            _resultOverlayRun = null;
            var levels = LevelPreviewFor(_editor.Config);
            var plan = _editor.Plan;
            // DCA-23: the ladder a start at the price would get - ending just before the level.
            if (levels is { StopLoss: { Ladder: LevelLadder.ToLevel } levelSl, Context: { } context } && plan != null && _editor.Market is { } market)
            {
                var fit = LevelStopLoss.FitLadder(levelSl, _editor.Config, context, plan.AnchorPrice, market.Rules, out _,
                    _editor.ValidationContext.CrossAccountEquity);
                plan = fit?.Plan ?? plan;
                levels = levels with { LadderFits = fit != null };
            }

            Overlay.ShowPreview(_chartSymbol, plan, _editor.Config.Averaging.Condition, DcaDynamics.ImpulseTrailing(_editor.Config) != null,
                DcaDynamics.Reentry(_editor.Config)?.PullbackPct, levels);

            // The preview belongs to the pair's own exchange - back from a result's Binance candles.
            if (_chartCandleSource != null)
            {
                _ = InvokeAsync(() => UseChartCandlesAsync(null));
            }
        }

        /// <summary>Switches the chart's candles for the shown pair (D2) and reloads it; no-op when unchanged.</summary>
        private async Task UseChartCandlesAsync(PerpSymbolInfo? perpetual)
        {
            if (_chartSymbol == null || (perpetual?.Exchange == _chartCandleSource?.Exchange && perpetual?.Symbol == _chartCandleSource?.Symbol))
            {
                return;
            }

            _chartCandleSource = perpetual;
            ChartData.SetCandleSource(_chartSymbol, perpetual);
            StateHasChanged();
            if (_chart != null)
            {
                await _chart.ReloadAsync();
            }
        }

        /// <summary>A result is shown on the candles it was computed with: a run on Binance's archive for a Bybit pair
        /// shows Binance's candles (same prices as the zip files, checked in D1), older runs their own exchange's.</summary>
        private async Task ShowRunCandlesAsync(StoredBacktestRun run, BacktestResult result)
        {
            var (dataKey, dataSymbol) = BacktestService.DataSourceOf(run, result);
            var dataExchange = BacktestDataStore.ArchiveExchangeOf(dataKey) ?? dataKey;
            PerpSymbolInfo? perpetual = null;
            if (!string.Equals(dataExchange, run.Config.Exchange, StringComparison.OrdinalIgnoreCase) || dataSymbol != run.Config.Symbol)
            {
                perpetual = (await DataStore.GetSymbolsAsync(dataExchange)).FirstOrDefault(s => s.Symbol == dataSymbol);
            }

            await UseChartCandlesAsync(perpetual);
        }

        // ================================================================== backtests

        private async Task RunBacktestAsync()
        {
            var config = _editor.Config;
            if (_running || !_editor.IsFeasible || BacktestAssumptions.Validate(_assumptions, config).Count > 0)
            {
                return;
            }

            var settings = BacktestAssumptions.ForRun(_assumptions, config);
            (_dataSource, _dataSourceError) = await TryGetDataSourceAsync(config.Exchange, config.Symbol);
            if (_dataSourceError != null)
            {
                Snackbar.Add(_dataSourceError, Severity.Warning);
                return;
            }

            var (from, to) = _period.Resolve(_dataSource?.End ?? DateTime.UtcNow);
            var linkedConfig = _loadedConfig?.ConfigHash == DcaConfigSchema.ComputeHash(config) ? _loadedConfig : null;
            var name = linkedConfig?.Name ?? $"{config.Symbol} {(config.Direction == TradeDirection.Long ? "Long" : "Short")} {config.Leverage:0.##}x";

            // After the footer is back to normal - revealing the period can load chart history for a while.
            if (await RunWithProgressAsync(config, settings, from, to, linkedConfig?.Id, name) is { } outcome)
            {
                await ShowRunAsync(outcome.Run, outcome.Result, outcome.FromStore);
            }
        }

        /// <summary>A backtest with the footer's progress and "Abbrechen"; null when cancelled or failed (a snackbar
        /// says so). Also for the optimizer's candidates (O3).</summary>
        /// <param name="features">The indicator features to compute (null = what the configuration reads) - a candidate of
        /// an optimization with conditions passes its job's (I4), so it reads values computed over the same history.</param>
        private async Task<BacktestRunOutcome?> RunWithProgressAsync(DcaBotConfig config, BacktestSettings settings, DateTime from, DateTime to, long? configId,
            string name, IReadOnlyCollection<FeatureDefinition>? features = null)
        {
            _runCts = new CancellationTokenSource();
            _running = true;
            _progress = null;
            StateHasChanged();

            // Created on the UI context, so every report lands there.
            var progress = new Progress<BacktestProgress>(p =>
            {
                _progress = p;
                StateHasChanged();
            });

            try
            {
                var outcome = await Backtests.RunAsync(config, settings, from, to, configId, name, progress, _runCts.Token, features);
                if (outcome.FromStore)
                {
                    Snackbar.Add("Identischer Backtest war schon gespeichert - Ergebnis aus dem Speicher.", Severity.Info);
                }

                return outcome;
            }
            catch (Exception ex) when (ex is OperationCanceledException || _runCts.IsCancellationRequested)
            {
                // Also an exchange error while cancelling: whatever the cancelled request reported, the user cancelled.
                Snackbar.Add("Backtest abgebrochen.", Severity.Normal);
                return null;
            }
            catch (Exception ex)
            {
                Snackbar.Add($"Backtest fehlgeschlagen: {ex.Message}", Severity.Error);
                return null;
            }
            finally
            {
                _running = false;
                _progress = null;
                _runCts.Dispose();
                _runCts = null;
                StateHasChanged();
            }
        }

        // ================================================================== optimizer (O3)

        /// <summary>"Optimieren" in the footer: the dialog, then the job in the background - or, while one runs, its
        /// progress in the bot list.</summary>
        private async Task OpenOptimizeAsync()
        {
            if (Optimizer.IsRunning)
            {
                _listTab = BotListTab.Optimization;
                StateHasChanged();
                return;
            }

            var config = _editor.Config;
            if (_running || !_editor.IsFeasible || BacktestAssumptions.Validate(_assumptions, config).Count > 0)
            {
                return;
            }

            (_dataSource, _dataSourceError) = await TryGetDataSourceAsync(config.Exchange, config.Symbol);
            if (_dataSourceError != null || _dataSource is not { } source)
            {
                Snackbar.Add(_dataSourceError ?? "Keine Kursdaten für dieses Paar.", Severity.Warning);
                return;
            }

            var rules = _editor.Market?.Rules;
            var settingsPreview = BacktestAssumptions.ForRun(_assumptions, config);
            var last = Optimizer.Current?.Request is { } previous
                ? new OptimizeDialog.Choice(previous.Template.Direction, previous.Template.Leverage, _period, previous.Goal, previous.Limits, previous.Effort,
                    previous.Robustness?.WalkForward ?? true)
                : null;
            var parameters = new DialogParameters<OptimizeDialog>
            {
                { d => d.Template, config },
                { d => d.MaxLeverage, rules?.MaxLeverage ?? 125m },
                { d => d.Period, _period },
                { d => d.DataEnd, source.End },
                { d => d.DataSourceLabel, $"{source.Exchange} {source.Symbol} (Archiv) bis {BotFormat.Date(source.End.AddDays(-1))} · Regeln/Gebühren: {config.Exchange}" },
                { d => d.AssumptionsLabel, rules == null ? "–" : BotFormat.Assumptions(settingsPreview, BacktestRunner.EffectiveRules(rules, settingsPreview), config) },
                { d => d.Last, last },
                { d => d.Threads, OptimizationService.Threads }
            };
            var dialog = await DialogService.ShowAsync<OptimizeDialog>("Optimieren", parameters,
                new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true, CloseOnEscapeKey = true });
            if (await dialog.Result is not { Canceled: false, Data: OptimizeDialog.Choice choice })
            {
                return;
            }

            var template = config with { Direction = choice.Direction, Leverage = choice.Leverage };
            var (from, to) = choice.Period.Resolve(source.End);
            try
            {
                Optimizer.Start(new OptimizationRequest(template, BacktestAssumptions.ForRun(_assumptions, template), from, to, choice.Period.Label,
                    choice.Goal, choice.Limits, choice.Effort, choice.Robustness));
            }
            catch (InvalidOperationException ex)
            {
                Snackbar.Add(ex.Message, Severity.Warning);
                return;
            }

            _listTab = BotListTab.Optimization;
            StateHasChanged();
        }

        /// <summary>"Ins Panel übernehmen": the candidate's configuration into the editor (not a saved one).</summary>
        private async Task ApplyCandidateAsync(DcaBotConfig config)
        {
            _loadedConfig = null;
            await LoadIntoPanelAsync(config);
            Snackbar.Add("Konfiguration des Kandidaten ins Panel übernommen.", Severity.Success);
        }

        /// <summary>"Als Backtest speichern": a full run on exactly the job's data and assumptions, linked to the
        /// candidate, then shown in chart and result tab. Its figures must equal the ranking's (same run key) - a
        /// difference is reported, it would be a bug.</summary>
        private async Task SaveCandidateAsync(CandidateSelection selection)
        {
            if (selection.Candidates.FirstOrDefault() is not { } candidate)
            {
                return;
            }

            if (await RunCandidateAsync(selection.Job, candidate) is { } outcome)
            {
                await ShowRunAsync(outcome.Run, outcome.Result, outcome.FromStore);
            }
        }

        /// <summary>"Vergleichen": the candidates' full runs (computed where missing) in the comparison dialog.</summary>
        private async Task CompareCandidatesAsync(CandidateSelection selection)
        {
            var runs = new List<StoredBacktestRun>();
            foreach (var candidate in selection.Candidates)
            {
                var run = candidate.BacktestRunId is { } id ? await Store.GetRunAsync(id) : null;
                if (run == null)
                {
                    if (await RunCandidateAsync(selection.Job, candidate) is not { } outcome)
                    {
                        return;
                    }

                    run = outcome.Run;
                }

                runs.Add(run);
            }

            if (_botList != null)
            {
                await _botList.RefreshAsync();
            }

            var parameters = new DialogParameters<BacktestCompareDialog> { { d => d.Runs, runs } };
            await DialogService.ShowAsync<BacktestCompareDialog>("Backtests vergleichen", parameters,
                new DialogOptions { MaxWidth = MaxWidth.ExtraLarge, FullWidth = true, CloseButton = true, CloseOnEscapeKey = true });
        }

        private async Task<BacktestRunOutcome?> RunCandidateAsync(StoredOptimizationJob job, StoredOptimizationCandidate candidate)
        {
            _panelOpen = true; // the footer shows the progress
            var name = candidate.IsTemplate
                ? $"Optimierung #{job.Id} Ihre Einstellung"
                : candidate.IsTwin && candidate.Rank == null
                    ? $"Optimierung #{job.Id} statischer Zwilling"
                    : $"Optimierung #{job.Id} Rang {candidate.Rank?.ToString(BotFormat.Culture) ?? "–"}";
            // I4: with the job's features - over the same history the optimizer read them from.
            var universe = ParameterSpace.FeatureUniverse(job.Template);
            var outcome = await RunWithProgressAsync(candidate.Config, job.Settings, job.From, job.To, null, name, universe.Count > 0 ? universe : null);
            if (outcome == null)
            {
                return null;
            }

            await Store.SetOptimizationCandidateRunAsync(candidate.Id, outcome.Run.Id);
            // With walk-forward (O4) the ranking's figures are those of the training sections, the backtest covers the whole period.
            // An excluded run (the template beyond a limit) was aborted early - its figures end there.
            if (job.MainPart.IsWhole && candidate.Score != null && candidate.Metrics is { } expected
                && BacktestResultSerializer.SerializeMetrics(expected) != BacktestResultSerializer.SerializeMetrics(outcome.Result.Metrics))
            {
                Snackbar.Add($"Achtung: Die Kennzahlen des Backtests weichen von der Rangliste ab (Netto {BotFormat.SignedPercent(outcome.Result.Metrics.NetProfitPct)} statt " +
                             $"{BotFormat.SignedPercent(expected.NetProfitPct)}). Bitte melden - Optimierer und Backtest müssen gleich rechnen.", Severity.Warning);
            }

            return outcome;
        }

        /// <summary>Desktop only (O3): not below the tablet breakpoint and not on phones/tablets.</summary>
        private bool ShowOptimization => !IsMobile && (DeviceInfo.Current.Platform == DevicePlatform.WinUI || DeviceInfo.Current.Platform == DevicePlatform.MacCatalyst);

        /// <summary>Only the start and end of a job change the page (footer button); the bot list follows the
        /// progress itself.</summary>
        private void OnOptimizerChanged()
        {
            var running = Optimizer.IsRunning;
            if (running != _optimizerWasRunning)
            {
                _optimizerWasRunning = running;
                _ = InvokeAsync(StateHasChanged);
            }
        }

        /// <summary>A run from the list: its pair into the chart (the panel keeps its own configuration), then the result.</summary>
        private async Task ShowStoredRunAsync(StoredBacktestRun run)
        {
            if (await Store.GetRunResultAsync(run.Id) is not { } result)
            {
                Snackbar.Add("Backtest-Ergebnis nicht gefunden.", Severity.Warning);
                return;
            }

            await ShowRunAsync(run, result, fromStore: true);

            // Runs stored before the hold benchmark existed get it once, from the local market data.
            if (result.Benchmark == null)
            {
                try
                {
                    var completed = await Backtests.EnsureBenchmarkAsync(run, result);
                    if (completed.Benchmark != null && _shownRun?.Id == run.Id)
                    {
                        _shownResult = completed;
                        StateHasChanged();
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Bots] benchmark of run {run.Id} failed: {ex}");
                }
            }
        }

        private async Task ShowRunAsync(StoredBacktestRun run, BacktestResult result, bool fromStore)
        {
            _shownRun = run;
            _shownResult = result;
            _shownFromStore = fromStore;
            _resultOverlayRun = run;
            _listTab = BotListTab.Result;
            StateHasChanged();

            // The result is already in the list; the chart part must not take the page down - an exception escaping
            // an event handler stops Blazor's renderer for good (seen live: frozen UI after a run without data).
            try
            {
                await ShowSymbolOfAsync(run.Config);
                await ShowRunCandlesAsync(run, result);
                RedrawOverlay();
                if (_chart != null && !await _chart.RevealRangeAsync(run.From, run.To))
                {
                    // Long runs (D1: up to 5 years) lie beyond the chart's history limit on short intervals, or have
                    // more bars than the chart is wide - then only their end is shown.
                    Snackbar.Add("Der Zeitraum passt bei diesem Intervall nicht ganz in den Chart - für lange Zeiträume ein gröberes Intervall wählen (z. B. 1D).",
                        Severity.Info);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Bots] showing run {run.Id} in the chart failed: {ex}");
                Snackbar.Add($"Das Ergebnis konnte im Chart nicht angezeigt werden: {ex.Message}", Severity.Warning);
            }
        }

        private async Task RevealCycleAsync(CycleSummary cycle)
        {
            if (_chart != null && !await _chart.RevealRangeAsync(cycle.StartedAt, cycle.ClosedAt))
            {
                Snackbar.Add("Der Zyklus liegt zu weit zurück oder ist zu lang für dieses Intervall - ein gröberes Intervall wählen.", Severity.Info);
            }
        }

        // ================================================================== saved configurations

        private async Task LoadConfigAsync(StoredBotConfig stored)
        {
            _loadedConfig = stored;
            await LoadIntoPanelAsync(stored.Config);
        }

        /// <summary>A run's configuration into the panel; it counts as the saved one only if that is still identical.</summary>
        private async Task LoadRunConfigAsync(StoredBacktestRun run)
        {
            var saved = run.ConfigId is { } id ? await Store.GetConfigAsync(id) : null;
            _loadedConfig = saved?.ConfigHash == run.ConfigHash ? saved : null;
            await LoadIntoPanelAsync(run.Config);
        }

        private async Task LoadIntoPanelAsync(DcaBotConfig config)
        {
            _panelOpen = true;
            _resultOverlayRun = null;
            // The pair first: ShowSymbolOfAsync compares with the editor - after _editor.Update it saw "same pair" and kept the
            // previous pair's chart and market (seen live 2026-10-28: a BTCUSDT configuration planned at NEAR's price and rules).
            await ShowSymbolOfAsync(config);
            _editor.Update(_ => config);
            SyncAccountEquity();
            RedrawOverlay();
            StateHasChanged();
        }

        private async Task SaveConfigAsync()
        {
            var config = _editor.Config;
            var defaultName = $"{config.Symbol} {(config.Direction == TradeDirection.Long ? "Long" : "Short")} {config.Leverage:0.##}x";
            var parameters = new DialogParameters<NameDialog>
            {
                { d => d.Title, "Konfiguration speichern" },
                { d => d.Name, _loadedConfig?.Name ?? defaultName },
                { d => d.Note, _loadedConfig?.Note },
                { d => d.ShowNote, true },
                { d => d.SubmitLabel, _loadedConfig != null ? "Überschreiben" : "Speichern" },
                { d => d.SecondaryLabel, _loadedConfig != null ? "Als neue Konfiguration" : null }
            };
            var dialog = await DialogService.ShowAsync<NameDialog>("Konfiguration speichern", parameters, new DialogOptions { CloseOnEscapeKey = true });
            if (await dialog.Result is not { Canceled: false, Data: NameDialog.NameResult named })
            {
                return;
            }

            if (_loadedConfig != null && !named.Secondary)
            {
                await Store.UpdateConfigAsync(_loadedConfig.Id, named.Name, config, named.Note);
                _loadedConfig = await Store.GetConfigAsync(_loadedConfig.Id);
            }
            else
            {
                _loadedConfig = await Store.InsertConfigAsync(named.Name, config, named.Note);
            }

            Snackbar.Add($"„{named.Name}“ gespeichert.", Severity.Success);
            if (_botList != null)
            {
                await _botList.RefreshAsync();
            }
        }

        /// <summary>Start = the candle's open time, end = its close time; the panel opens so the footer shows the new
        /// period.</summary>
        private Task SetPeriodFromChartAsync(BacktestPeriod period) => InvokeAsync(() =>
        {
            _period = period;
            _panelOpen = true;
            Snackbar.Add($"Backtest-Zeitraum: {period.Label}", Severity.Info);
            StateHasChanged();
        });

        private void OnAvailableCapitalChanged(decimal capital)
        {
            AppConfig.BotBacktestCapital = capital;
            _ = AppConfig.SaveAsync();
            _editor.SetAvailableCapital(capital);
        }

        // ================================================================== helpers

        /// <summary>The pair's backtest data source, or the German reason why there is none.</summary>
        private async Task<(BacktestDataSource? Source, string? Error)> TryGetDataSourceAsync(string exchange, string symbol)
        {
            try
            {
                return (await Backtests.GetDataSourceAsync(exchange, symbol), null);
            }
            catch (MarketDataException ex)
            {
                return (null, ex.Message);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Bots] data source of {exchange} {symbol} failed: {ex}");
                return (null, $"Kursarchiv nicht erreichbar: {ex.Message}");
            }
        }

        private static string ChartId(PerpSymbolInfo symbol) => $"{symbol.Exchange}-{symbol.BaseAsset}-{symbol.QuoteAsset}";

        private static (string Exchange, string BaseAsset, string QuoteAsset) TryParse(string watchlistId)
        {
            try
            {
                return PerpSymbolResolver.ParseWatchlistId(watchlistId);
            }
            catch (FormatException)
            {
                return (string.Empty, watchlistId, string.Empty);
            }
        }

        public async ValueTask DisposeAsync()
        {
            _priceTimer?.Dispose();
            _runCts?.Cancel();
            Optimizer.Changed -= OnOptimizerChanged; // the job itself goes on
            Overlay.Clear();

            if (_interop != null)
            {
                try
                {
                    await _interop.InvokeVoidAsync("teardownRowResize", _listHandleId);
                    await _interop.DisposeAsync();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Bots] interop teardown failed: {ex.Message}");
                }
            }

            _dotNetRef?.Dispose();
        }
    }
}
