using CoinMonsterMaui.Net.Auth;
using CoinMonsterMaui.Net.Data;
using CoinMonsterMaui.Net.Services;
using CoinMonsterMaui.Net.Services.Bots;
using CoinMonsterMaui.Net.Services.ChartAdapters;
using CoinMonsterMaui.Net.Services.Rest;
using CryptoManager.Net.Bots.Market;
using CryptoManager.Net.Charts.Abstractions;
using CryptoManager.Net.CoinGecko;
using CryptoManager.Net.Trading;
using CryptoManager.Net.Trading.Abstractions;
using CryptoManager.Net.Trading.Auth;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor.Services;

namespace CoinMonsterMaui.Net
{
    /// <summary>
    /// Chart/market data (SymbolsController/KlinesController) stays [AllowAnonymous] and needs no auth - see
    /// the plain HttpClient registrations for SymbolService/KlineService below. Trading (Order-Panel) is the
    /// one part of this app that needs a login, and only in ServerAccount mode - see
    /// doc/Architeture/CoinMonsterMaui-Trading-Modes.md for the two-mode rationale.
    /// </summary>
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            // Microsoft.Data.Sqlite needs the native provider registered once before first use on every
            // platform (Android/iOS in particular won't resolve it implicitly) - SQLitePCLRaw.bundle_e_sqlite3
            // supplies e_sqlite3 for each MAUI target, this just wires it up.
            SQLitePCL.Batteries_V2.Init();

            var appConfig = AppConfiguration.LoadAppConfiguration();

            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                });

            builder.Services.AddMauiBlazorWebView();
#if DEBUG
            builder.Services.AddBlazorWebViewDeveloperTools();
            builder.Logging.AddDebug();
#endif
            builder.Services.AddMudServices();

            builder.Services.AddSingleton(appConfig);
            builder.Services.AddSingleton(_ => new CandleCache(appConfig));
            builder.Services.AddSingleton(_ => new CoinMetadataCache(appConfig));
            builder.Services.AddSingleton<AppStatusService>();

            // Talks straight to CoinGecko's public API, independent of the CryptoManager.Net server - the
            // reusable piece (CryptoManager.Net.CoinGecko) is host-agnostic on purpose, so the server can
            // register the exact same ICoinMetadataService later instead of a separate implementation.
            builder.Services.AddSingleton<ICoinMetadataService>(_ => new CoinGeckoMetadataService());
            builder.Services.AddSingleton<CoinMetadataSyncService>();

            builder.Services.AddHttpClient<SymbolService>(client => client.BaseAddress = new Uri(appConfig.ServerUrl));
            builder.Services.AddHttpClient<KlineService>(client => client.BaseAddress = new Uri(appConfig.ServerUrl));
            builder.Services.AddHttpClient<TradingViewService>(client => client.BaseAddress = new Uri(appConfig.ServerUrl));

            // TradingViewIndicatorCache backs both the live chart's TradingView indicators (write-through +
            // instant display, AppTradingViewChartIndicators - only active with AppFeatures.
            // TradingViewIndicators on) and the future backtesting feature (AppTradingViewIndicatorProvider,
            // not wired into any page yet).
            builder.Services.AddSingleton(_ => new TradingViewIndicatorCache(appConfig));
            builder.Services.AddSingleton<AppTradingViewIndicatorProvider>();
            builder.Services.AddTransient<AppTradingViewChartIndicators>();

            // DCA-Futures-Bot backtest data (doc/Architeture/Feature DCA-Futures-Bot, story DCA-2): PERPETUAL candles,
            // funding and symbol rules straight from the exchange's public API - no server, no API key - kept
            // permanently in their own backtest.db (CandleCache above prunes 1m candles after two days and holds spot
            // candles, unusable for a futures backtest).
            // Backtest candles themselves come only from Binance's zip archive (decided 2026-10-26, ARCHITEKTUR §12.1a).
            builder.Services.AddSingleton<IPerpMarketDataSource>(_ => new ExchangePerpMarketDataSource());
            builder.Services.AddSingleton<IPerpArchiveSource>(_ => new BinanceArchiveSource());
            builder.Services.AddSingleton(sp => new BacktestDataStore(appConfig.DataPath, sp.GetRequiredService<IPerpMarketDataSource>(),
                sp.GetRequiredService<IPerpArchiveSource>()));

            // DCA-bot page (/bots, ARCHITEKTUR §7.4): per page instance - perpetual chart data (its symbol resolutions are
            // cached per instance), the overlay preview and the page's own chart state.
            builder.Services.AddSingleton(_ => new BotStore(appConfig.DataPath));
            builder.Services.AddSingleton<BacktestService>();
            // O3: one optimization job at a time for the whole app - it goes on while the page is closed.
            builder.Services.AddSingleton<OptimizationService>();
            builder.Services.AddTransient<PerpChartDataProvider>();
            builder.Services.AddTransient<DcaOverlaySource>();
            builder.Services.AddTransient<AppBotsChartSettingsStore>();

            builder.Services.AddTransient<IChartDataProvider, AppChartDataProvider>();
            builder.Services.AddTransient<IWatchlistProvider, AppWatchlistProvider>();
            builder.Services.AddTransient<IIndicatorDataProvider, AppIndicatorDataProvider>();
            builder.Services.AddTransient<IChartSettingsStore, AppChartSettingsStore>();
            builder.Services.AddTransient<IOrderPanelSettingsStore, AppOrderPanelSettingsStore>();

            // Trading (Order-Panel) - see doc/Architeture/CoinMonsterMaui-Trading-Modes.md. Both branches
            // are registered as ITradingClient factories re-evaluated on every resolve (Transient), so
            // AppConfiguration.ConnectionMode/ServerApiKeyId/StandaloneExchange changes made on the Account
            // page take effect the next time a page injects ITradingClient - no DI rebuild needed, even
            // though the architecture doc's own "restart to switch modes" note stays the conservative
            // default recommendation to the user (other assumptions elsewhere may still assume one mode per
            // app session).
            builder.Services.AddSingleton<IAuthStore, SecureStorageAuthStore>();
            builder.Services.AddSingleton(sp => new StandaloneApiKeyStore(appConfig));
            builder.Services.AddTransient<JwtAuthDelegatingHandler>(sp =>
                new JwtAuthDelegatingHandler(sp.GetRequiredService<IAuthStore>(), new Uri(appConfig.ServerUrl)));
            builder.Services.AddHttpClient("CryptoManagerServer", client => client.BaseAddress = new Uri(appConfig.ServerUrl))
                .AddHttpMessageHandler<JwtAuthDelegatingHandler>();

            builder.Services.AddTransient<ITradingClient>(sp =>
            {
                if (appConfig.ConnectionMode == ConnectionMode.Standalone)
                {
                    var keyStore = sp.GetRequiredService<StandaloneApiKeyStore>();
                    return new DirectExchangeTradingClient(ct => keyStore.GetCredentialsAsync(ct));
                }

                var httpClient = sp.GetRequiredService<IHttpClientFactory>().CreateClient("CryptoManagerServer");
                return new ServerTradingClient(httpClient, appConfig.ServerApiKeyId ?? 0);
            });

            return builder.Build();
        }
    }
}
