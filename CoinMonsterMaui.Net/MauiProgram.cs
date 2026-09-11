using CoinMonsterMaui.Net.Data;
using CoinMonsterMaui.Net.Services;
using CoinMonsterMaui.Net.Services.ChartAdapters;
using CoinMonsterMaui.Net.Services.Rest;
using CryptoManager.Net.Charts.Abstractions;
using CryptoManager.Net.CoinGecko;
using Microsoft.Extensions.Logging;
using MudBlazor.Services;

namespace CoinMonsterMaui.Net
{
    /// <summary>
    /// v1 has no login/auth (SymbolsController/KlinesController are both [AllowAnonymous] server-side) - so
    /// unlike CryptoSeeker.Net's MauiProgram.cs, there's no JWT handler/auth store to wire up here, just a
    /// plain HttpClient per REST service pointed at the configured server.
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
            builder.Services.AddSingleton(_ => new IndicatorCache(appConfig));
            builder.Services.AddSingleton(_ => new CoinMetadataCache(appConfig));
            builder.Services.AddSingleton<AppStatusService>();

            // Talks straight to CoinGecko's public API, independent of the CryptoManager.Net server - the
            // reusable piece (CryptoManager.Net.CoinGecko) is host-agnostic on purpose, so the server can
            // register the exact same ICoinMetadataService later instead of a separate implementation.
            builder.Services.AddSingleton<ICoinMetadataService>(_ => new CoinGeckoMetadataService());
            builder.Services.AddSingleton<CoinMetadataSyncService>();

            builder.Services.AddHttpClient<SymbolService>(client => client.BaseAddress = new Uri(appConfig.ServerUrl));
            builder.Services.AddHttpClient<KlineService>(client => client.BaseAddress = new Uri(appConfig.ServerUrl));

            builder.Services.AddTransient<IChartDataProvider, AppChartDataProvider>();
            builder.Services.AddTransient<IWatchlistProvider, AppWatchlistProvider>();
            builder.Services.AddTransient<IIndicatorDataProvider, AppIndicatorDataProvider>();
            builder.Services.AddTransient<IChartSettingsStore, AppChartSettingsStore>();

            return builder.Build();
        }
    }
}
