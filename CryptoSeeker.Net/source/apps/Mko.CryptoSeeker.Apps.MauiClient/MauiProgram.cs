using ApexCharts;
using CryptoManager.Net.Charts.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mko.CryptoSeeker.Apps.MauiClient.Auth;
using Mko.Cryptoseeker.Contracts;
using Mko.Cryptoseeker.Services.RepositoryService;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.Controls.Ticker.Pages;
using Mko.CryptoSeeker.Controls.Ticker.Services.ChartAdapters;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Services.CryptoManagerClient;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Auth;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Internal;
using Mko.CryptoSeeker.Services.TickerService;
using MudBlazor.Services;
using Radzen;

/// <summary>
/// Initializes and configures the Maui application, including dependency injection for the CryptoManager
/// server API client and the app's own services.
/// </summary>
namespace Mko.CryptoSeeker.Apps.MauiClient
{
    public static class MauiProgram
    {
        /// <summary>
        /// Creates and configures the Maui application.
        /// This method sets up the application's UI framework, fonts, logging, and registers services for
        /// interacting with the CryptoManager server (which itself talks to the exchanges) and managing
        /// application data.
        /// </summary>
        /// <returns>A configured <see cref="MauiApp"/> instance ready to be run.</returns>
        public static MauiApp CreateMauiApp()
        {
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
            builder.Services.AddRadzenComponents();
            builder.Services.AddMudServices();

            builder.Services.AddSingleton(appConfig);

            builder.Services.AddSingleton<ICryptoManagerAuthStore, SecureStorageAuthStore>();
            builder.Services.AddTransient<JwtAuthDelegatingHandler>(sp =>
                new JwtAuthDelegatingHandler(sp.GetRequiredService<ICryptoManagerAuthStore>(), new Uri(appConfig.ServerUrl)));
            builder.Services.AddHttpClient<CryptoManagerRestClient>(client =>
            {
                client.BaseAddress = new Uri(appConfig.ServerUrl);
            }).AddHttpMessageHandler<JwtAuthDelegatingHandler>();
            builder.Services.AddSingleton(sp => new CryptoManagerWebSocketClient(new Uri(appConfig.ServerUrl), sp.GetRequiredService<ICryptoManagerAuthStore>()));

            builder.Services.AddSingleton<ISpotDataService, SpotDataService>();
            builder.Services.AddSingleton<IWatchListService, WatchListService>();
            builder.Services.AddTransient<ISymbolDataService, SymbolDataService>();
            builder.Services.AddSingleton<IRepositoryService, RepositoryService>();
            builder.Services.AddSingleton<IBackTestService, BackTestService>();

            // TradingChartPage (CryptoManager.Net.Charts, shared with CryptoManager.Net.UI) - full
            // functionality here (candles+indicators+checks+Heikin-Ashi+live), unlike CryptoManager.Net.UI
            // which only registers IChartDataProvider/IWatchlistProvider (no indicator pipeline there yet).
            builder.Services.AddTransient<IChartDataProvider, SeekerChartDataProvider>();
            builder.Services.AddTransient<IIndicatorDataProvider, SeekerIndicatorDataProvider>();
            builder.Services.AddTransient<IWatchlistProvider, SeekerWatchlistProvider>();

            builder.Services.AddLocalization();
            return builder.Build();
        }
    }
}
