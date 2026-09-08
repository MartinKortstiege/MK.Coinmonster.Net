using ApexCharts;
using Binance.Net;
using Binance.Net.Clients;
using Binance.Net.Clients.SpotApi;
using Binance.Net.Interfaces.Clients;
using Bitget.Net.Objects;
using Bybit.Net;
using CryptoExchange.Net.Authentication;
using CryptoExchange.Net.Interfaces.CommonClients;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mko.Cryptoseeker.Contracts;
using Mko.Cryptoseeker.Services.RepositoryService;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.Controls.Ticker.Pages;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Services.TickerService;
using Mko.CryptoSeeker.Services.TickerService.Clients;
using Mko.CryptoSeeker.Services.TickerService.SocketClients;
using OKX.Net;
using OKX.Net.Clients;
using OKX.Net.Objects;
using Radzen;

/// <summary>
/// Initializes and configures the Maui application, including dependency injection for various services
/// and API clients for cryptocurrency exchanges.
/// </summary>
namespace Mko.CryptoSeeker.Apps.MauiClient
{
    public static class MauiProgram
    {
        /// <summary>
        /// Creates and configures the Maui application.
        /// This method sets up the application's UI framework, fonts, logging,
        /// and registers services for interacting with cryptocurrency exchanges
        /// and managing application data. It loads API credentials from configuration
        /// and conditionally registers exchange-specific clients.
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


            builder.Services.AddSingleton<AppConfiguration>(appConfig);
            if (appConfig != null && appConfig.ApiCredentials.Any(x => x.ExchangeType == ExchangeEnum.Binance))
            {
                var b = appConfig.ApiCredentials.First(x => x.ExchangeType == ExchangeEnum.Binance);
                builder.Services.AddBinance(restOptions =>
                {
                    restOptions.ApiCredentials = new ApiCredentials(b.Key, b.Secret);
                    ;
                }, socketOptions =>
                {
                    socketOptions.ApiCredentials = new ApiCredentials(b.Key, b.Secret);

                });
            }
            else
            {
                builder.Services.AddSingleton<IBinanceRestClient>(_ => new BinanceRestClient());
            }
            if (appConfig != null && appConfig.ApiCredentials.Any(x => x.ExchangeType == ExchangeEnum.OKX))
            {
                var b = appConfig.ApiCredentials.First(x => x.ExchangeType == ExchangeEnum.OKX);
                builder.Services.AddOKX(options =>
                {
                    options.ApiCredentials = new OKXApiCredentials(b.Key, b.Secret, b.PassPhrase);
                });
            }

            if (appConfig != null && appConfig.ApiCredentials.Any(x => x.ExchangeType == ExchangeEnum.Bybit))
            {
                var b = appConfig.ApiCredentials.First(x => x.ExchangeType == ExchangeEnum.Bybit);
                builder.Services.AddBybit(options =>
                {
                    options.AutoTimestamp = true;
                    options.ApiCredentials = new ApiCredentials(b.Key, b.Secret );
                });
            }
            if (appConfig != null && appConfig.ApiCredentials.Any(x => x.ExchangeType == ExchangeEnum.Bitget))
            {
                var b = appConfig.ApiCredentials.First(x => x.ExchangeType == ExchangeEnum.Bitget);
                builder.Services.AddBitget(options =>
                {
                    options.ApiCredentials = new BitgetApiCredentials(b.Key, b.Secret, b.PassPhrase);
                });
            }


            builder.Services.AddSingleton<IExchangeRestClientCollection, ExchangeRestClientCollection>();
            builder.Services.AddSingleton<IExchangeSocketClientCollection, ExchangeSocketClientCollection>();

            builder.Services.AddSingleton<ISpotDataService, SpotDataService>();
           // builder.Services.AddSingleton<ISpotDataService, SpotDataService>();
            builder.Services.AddSingleton<IWatchListService, WatchListService>();
            builder.Services.AddTransient<ISymbolDataService, SymbolDataService>();
            builder.Services.AddSingleton<IRepositoryService, RepositoryService>();
            builder.Services.AddSingleton<IBackTestService, BackTestService>();
            builder.Services.AddLocalization();
            return builder.Build();
        }

      
    }
}

