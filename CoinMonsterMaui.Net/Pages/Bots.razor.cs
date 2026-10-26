using CoinMonsterMaui.Net.Components.Bots;
using CoinMonsterMaui.Net.Data;
using CoinMonsterMaui.Net.Services.Bots;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;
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

        /// <summary>The saved configuration the panel was loaded from (or last saved as) - "Speichern" overwrites it.</summary>
        private StoredBotConfig? _loadedConfig;

        /// <summary>Right click on a candle: the backtest period from/to that candle (one instance - a new list on
        /// every render would be a changed chart parameter each time).</summary>
        private IReadOnlyList<ChartContextMenuItem> _candleMenu = [];

        /// <summary>Below Breakpoint.Sm panel and chart are switched instead of shown side by side (house convention,
        /// ARCHITEKTUR §7.4).</summary>
        private bool IsMobile => _breakpoint == Breakpoint.Xs;

        protected override void OnInitialized()
        {
            // Exchange/symbol are filled in as soon as the chart reports its pair (SymbolChanged fires once after the
            // chart chose its initial symbol).
            _editor = new DcaConfigEditor(DcaBotConfig.CreateDefault(string.Empty, string.Empty), market: null, AppConfig.BotBacktestCapital);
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
            Overlay.ShowPreview(_chartSymbol, _editor.Plan);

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

            BacktestRunOutcome? outcome = null;
            try
            {
                outcome = await Backtests.RunAsync(config, settings, from, to, linkedConfig?.Id, name, progress, _runCts.Token);
                if (outcome.FromStore)
                {
                    Snackbar.Add("Identischer Backtest war schon gespeichert - Ergebnis aus dem Speicher.", Severity.Info);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException || _runCts.IsCancellationRequested)
            {
                // Also an exchange error while cancelling: whatever the cancelled request reported, the user cancelled.
                Snackbar.Add("Backtest abgebrochen.", Severity.Normal);
            }
            catch (Exception ex)
            {
                Snackbar.Add($"Backtest fehlgeschlagen: {ex.Message}", Severity.Error);
            }
            finally
            {
                _running = false;
                _progress = null;
                _runCts.Dispose();
                _runCts = null;
                StateHasChanged();
            }

            // After the footer is back to normal - revealing the period can load chart history for a while.
            if (outcome != null)
            {
                await ShowRunAsync(outcome.Run, outcome.Result, outcome.FromStore);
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
            _editor.Update(_ => config);
            _resultOverlayRun = null;
            SyncAccountEquity();
            await ShowSymbolOfAsync(config);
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
