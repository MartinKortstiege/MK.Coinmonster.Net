using CoinMonsterMaui.Net.Services.Bots;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;
using CryptoManager.Net.Charts;
using MudBlazor;

namespace CoinMonsterMaui.Net.Pages
{
    /// <summary>
    /// Owns the editor and couples panel and chart in both directions (decided 2026-10-23, ARCHITEKTUR §12.1): a pair
    /// picked in the chart (toolbar/watchlist) arrives via SymbolChanged and loads the panel's market; a pair picked in
    /// the panel switches the chart via SelectSymbolAsync (which deliberately doesn't raise SymbolChanged again).
    /// The chart keeps speaking watchlist ids ("Bybit-BTC-USDT"), the editor the exchange's perpetual ("BTCUSDT").
    /// </summary>
    public partial class Bots
    {
        private static readonly TimeSpan PricePollInterval = TimeSpan.FromSeconds(5);
        private static readonly IReadOnlyList<(bool Value, string Label)> MobileViews = [(false, "Chart"), (true, "Bot")];

        private TradingChartPage? _chart;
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
        private bool _panelOpen = true;
        private bool _mobileShowPanel;
        private Breakpoint _breakpoint = Breakpoint.Lg;
        private PeriodicTimer? _priceTimer;

        /// <summary>Below Breakpoint.Sm panel and chart are switched instead of shown side by side (house convention,
        /// ARCHITEKTUR §7.4).</summary>
        private bool IsMobile => _breakpoint == Breakpoint.Xs;

        protected override void OnInitialized()
        {
            // Exchange/symbol are filled in as soon as the chart reports its pair (SymbolChanged fires once after the
            // chart chose its initial symbol).
            _editor = new DcaConfigEditor(DcaBotConfig.CreateDefault(string.Empty, string.Empty), market: null, AppConfig.BotBacktestCapital);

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

        private void OnBreakpointChanged(Breakpoint breakpoint)
        {
            _breakpoint = breakpoint;
            StateHasChanged();
        }

        /// <summary>Chart → panel.</summary>
        private Task OnChartSymbolChangedAsync(string symbol) => LoadMarketAsync(symbol);

        /// <summary>Panel → chart.</summary>
        private async Task SelectPerpAsync(PerpSymbolInfo symbol)
        {
            var id = $"{symbol.Exchange}-{symbol.BaseAsset}-{symbol.QuoteAsset}";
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
            UpdateOverlay();
            StateHasChanged();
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
                        UpdateOverlay();
                        StateHasChanged();
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Bots] price poll failed: {ex.Message}");
                }
            }
        }

        private void UpdateOverlay()
        {
            if (_chartSymbol != null && !_loadingMarket)
            {
                Overlay.ShowPreview(_chartSymbol, _editor.Plan);
            }
        }

        private void OnAvailableCapitalChanged(decimal capital)
        {
            AppConfig.BotBacktestCapital = capital;
            _ = AppConfig.SaveAsync();
            _editor.SetAvailableCapital(capital);
        }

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

        public ValueTask DisposeAsync()
        {
            _priceTimer?.Dispose();
            Overlay.Clear();
            return ValueTask.CompletedTask;
        }
    }
}
