using Binance.Net.Clients;
using CryptoExchange.Net.Authentication;
using Mko.Cryptoseeker.Contracts;
using Mko.Cryptoseeker.Services.RepositoryService;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Services.TickerService;
using System.Text.Json;
using OKX.Net.Clients;
using OKX.Net.Objects;
using Bybit.Net.Clients;
using Mko.CryptoSeeker.Services.TickerService.Clients;
using Mko.CryptoSeeker.DomainModel.Enums;
using Bitget.Net.Clients;
using Bitget.Net.Objects;
using Mko.CryptoSeeker.Services.TickerService.SocketClients;


/// <summary>
/// Provides a collection of static helper methods primarily designed for testing purposes
/// within the CryptoSeeker application. This includes methods for initializing application configuration,
/// creating and configuring API client instances for various cryptocurrency exchanges,
/// and facilitating data loading, saving, and service setup for tests.
/// </summary>
namespace Mko.CryptoSeeker.Test
{
    public static class TestHelper
    {
        static AppConfiguration appConfig = null;
        /// <summary>
        /// Initializes the application configuration for testing.
        /// It loads the application settings and sets the data path to the test-specific path.
        /// </summary>
        public static void Init()
        {
            appConfig = AppConfiguration.LoadAppConfiguration();
            appConfig.DataPath = appConfig.DataPathTest;
        }

        /// <summary>
        /// Retrieves a configured instance of the Binance Socket Client for real-time market data.
        /// The client is initialized with API credentials obtained from the application configuration.
        /// </summary>
        /// <returns>A new <see cref="BinanceSocketClient"/> instance.</returns>
        public static BinanceSocketClient GetBinanceSocketClient()
        {
            var apiCredential = GetCredentials(ExchangeEnum.Binance);
            return new BinanceSocketClient(options =>
            {
                options.ApiCredentials = new ApiCredentials(apiCredential.Key, apiCredential.Secret);
            });
        }

        /// <summary>
        /// Retrieves a configured instance of the Binance REST Client for historical and account data.
        /// The client is initialized with API credentials obtained from the application configuration.
        /// </summary>
        /// <returns>A new <see cref="BinanceRestClient"/> instance.</returns>
        public static BinanceRestClient GetBinanceClient()
        {
           var apiCredential = GetCredentials(ExchangeEnum.Binance);
            return new BinanceRestClient(options =>
            {
                options.ApiCredentials = new ApiCredentials(apiCredential.Key, apiCredential.Secret);
            });
        }

        

        /// <summary>
        /// Retrieves a configured instance of the OKX REST Client for historical and account data.
        /// The client is initialized with API credentials including a passphrase, obtained from the application configuration.
        /// </summary>
        /// <returns>A new <see cref="OKXRestClient"/> instance.</returns>
        public static OKXRestClient GetOkxClient()
        {
            var apiCredential = GetCredentials(ExchangeEnum.OKX);
            return new OKXRestClient(options =>
            {
                options.ApiCredentials = new OKXApiCredentials(apiCredential.Key, apiCredential.Secret, apiCredential.PassPhrase);
            });
        }
        /// <summary>
        /// Retrieves a configured instance of the OKX Socket Client for real-time market data.
        /// The client is initialized with API credentials including a passphrase, obtained from the application configuration.
        /// </summary>
        /// <returns>A new <see cref="OKXSocketClient"/> instance.</returns>
        public static OKXSocketClient GetOkxSocketClient()
        {
            var apiCredential = GetCredentials(ExchangeEnum.OKX);
            return new OKXSocketClient(options =>
            {
                options.ApiCredentials = new OKXApiCredentials(apiCredential.Key, apiCredential.Secret, apiCredential.PassPhrase);
            });
        }

        /// <summary>
        /// Retrieves a configured instance of the Bybit REST Client for historical and account data.
        /// The client is initialized with API credentials obtained from the application configuration.
        /// Default options, including auto-timestamping, are set.
        /// </summary>
        /// <returns>A new <see cref="BybitRestClient"/> instance.</returns>
        public static BybitRestClient GetBybitClient()
        {
            var apiCredential = GetCredentials(ExchangeEnum.Bybit);

            BybitRestClient.SetDefaultOptions(options =>
            {
                options.AutoTimestamp = true;
                options.ApiCredentials = new ApiCredentials(apiCredential.Key, apiCredential.Secret);
                
            });
            return new BybitRestClient();
        }

        /// <summary>
        /// Retrieves a configured instance of the Bybit Socket Client for real-time market data.
        /// The client is initialized with API credentials obtained from the application configuration.
        /// </summary>
        /// <returns>A new <see cref="BybitSocketClient"/> instance.</returns>
        public static BybitSocketClient GetBybitSocketClient()
        {
            var apiCredential = GetCredentials(ExchangeEnum.Bybit);

            BybitRestClient.SetDefaultOptions(options =>
            {
                options.ApiCredentials = new ApiCredentials(apiCredential.Key, apiCredential.Secret);
            });
            return new BybitSocketClient();
        }

        private static BitgetRestClient GetBitgetClient()
        {
            var apiCredential = GetCredentials(ExchangeEnum.Bitget);

            return new BitgetRestClient(options =>
            {
                options.ApiCredentials = new BitgetApiCredentials(apiCredential.Key, apiCredential.Secret, apiCredential.PassPhrase);
            });
        }

        private static BitgetSocketClient GetBitgetSocketClient()
        {
            var apiCredential = GetCredentials(ExchangeEnum.Bitget);

            return new BitgetSocketClient(options =>
            {
                options.ApiCredentials = new BitgetApiCredentials(apiCredential.Key, apiCredential.Secret, apiCredential.PassPhrase);
            });
        }

        private static ApiCredential GetCredentials(ExchangeEnum exchange)
        {
            if (appConfig == null)
            {
                Init();
            }
            var apiCredential = appConfig.ApiCredentials.First(x => x.ExchangeType == exchange);
            return apiCredential;

        }

        /// <summary>
        /// Loads an array of <see cref="Candle"/> objects from a specified JSON file.
        /// The file is expected to be located in the application's test data path.
        /// </summary>
        /// <param name="fileName">The name of the file (including extension) containing the candle data.</param>
        /// <returns>An array of <see cref="Candle"/> objects, or <see langword="null"/> if the file does not exist or
        /// if deserialization fails.</returns>
        /// <exception cref="Newtonsoft.Json.JsonSerializationException">Thrown if the file content cannot be deserialized into an array of <see cref="Candle"/> objects.</exception>
        public static Candle[] LoadKlines(string fileName)
        {
            Candle[] data = null;
            var filePath = Path.Combine(GetDataPath(), fileName);
            if (File.Exists(filePath))
            {
                using (StreamReader file = File.OpenText(filePath))
                {
                    var json = file.ReadToEnd();
                    data = JsonSerializer.Deserialize<Candle[]>(json);
                }
            }
            return data;
        }

        /// <summary>
        /// Provides an <see cref="ExchangeSocketClientCollection"/> configured specifically for Binance.
        /// This is typically used for testing scenarios where only Binance socket data is relevant.
        /// </summary>
        /// <returns>An <see cref="ExchangeSocketClientCollection"/> instance with only the Binance socket client initialized.</returns>
        public static ExchangeSocketClientCollection GetSpotDataServiceSocketOnlyBinance()
        {
            var clientCollection = new ExchangeSocketClientCollection(TestHelper.GetBinanceSocketClient(), null, null, null);
            return clientCollection;
           //return new SpotDataService(clientCollection, GetRepository(), TestHelper.GetAppConfiguration());
        }


        /// <summary>
        /// Creates and returns a fully configured <see cref="SpotDataService"/> instance.
        /// This instance includes REST and Socket clients for all supported exchanges (Binance, OKX, Bybit, Bitget),
        /// along with a repository service and the application configuration.
        /// </summary>
        /// <returns>A new <see cref="SpotDataService"/> instance.</returns>
        public static SpotDataService GetSpotDataService()
        {
            var clientRestCollection = new ExchangeRestClientCollection(TestHelper.GetBinanceClient(), TestHelper.GetOkxClient(), TestHelper.GetBybitClient(), TestHelper.GetBitgetClient());
            var clientSocketCollection = new ExchangeSocketClientCollection(TestHelper.GetBinanceSocketClient(),TestHelper.GetOkxSocketClient(), TestHelper.GetBybitSocketClient(), TestHelper.GetBitgetSocketClient());
            return new SpotDataService(clientRestCollection,clientSocketCollection, GetRepository(), TestHelper.GetAppConfiguration());
        }
        /// <summary>
        /// Creates and returns a <see cref="SpotDataService"/> instance configured to only use Bybit clients (REST and Socket).
        /// This is useful for testing scenarios focused solely on Bybit exchange data.
        /// </summary>
        /// <returns>A new <see cref="SpotDataService"/> instance with Bybit clients.</returns>
        public static SpotDataService GetSpotDataServiceOnlyBybit()
        {
            var clientRestCollection = new ExchangeRestClientCollection(null, null, TestHelper.GetBybitClient(), null);
            var clientSocketCollection = new ExchangeSocketClientCollection(null, null, TestHelper.GetBybitSocketClient(), null);
            return new SpotDataService(clientRestCollection, clientSocketCollection, GetRepository(), TestHelper.GetAppConfiguration());
        }
        /// <summary>
        /// Creates and returns a <see cref="SpotDataService"/> instance configured to only use Bitget clients (REST and Socket).
        /// This is useful for testing scenarios focused solely on Bitget exchange data.
        /// </summary>
        /// <returns>A new <see cref="SpotDataService"/> instance with Bitget clients.</returns>
        public static SpotDataService GetSpotDataServiceOnlyBitGet()
        {
            var clientRestCollection = new ExchangeRestClientCollection(null, null, null, TestHelper.GetBitgetClient());
            var clientSocketCollection = new ExchangeSocketClientCollection(null, null, null, TestHelper.GetBitgetSocketClient());
            return new SpotDataService(clientRestCollection, clientSocketCollection, GetRepository(), TestHelper.GetAppConfiguration());
        }

      

        /// <summary>
        /// Creates and returns a <see cref="SpotDataService"/> instance configured to only use OKX clients (REST and Socket).
        /// This is useful for testing scenarios focused solely on OKX exchange data.
        /// </summary>
        /// <returns>A new <see cref="SpotDataService"/> instance with OKX clients.</returns>
        public static SpotDataService GetSpotDataServiceOnlyOkx()
        {
            var clientRestCollection = new ExchangeRestClientCollection(null, TestHelper.GetOkxClient(), null, null);
            var clientSocketCollection = new ExchangeSocketClientCollection(null, TestHelper.GetOkxSocketClient(), null, null);
            return new SpotDataService(clientRestCollection, clientSocketCollection, GetRepository(), TestHelper.GetAppConfiguration());
        }
        /// <summary>
        /// Creates and returns a <see cref="SpotDataService"/> instance configured to only use Binance clients (REST and Socket).
        /// This is useful for testing scenarios focused solely on Binance exchange data.
        /// </summary>
        /// <returns>A new <see cref="SpotDataService"/> instance with Binance clients.</returns>
        public static SpotDataService GetSpotDataServiceOnlyBinance()
        {
            var clientRestCollection = new ExchangeRestClientCollection(TestHelper.GetBinanceClient(), null, null, null);
            var clientSocketCollection = new ExchangeSocketClientCollection(TestHelper.GetBinanceSocketClient(),null, null, null );
            return new SpotDataService(clientRestCollection, clientSocketCollection, GetRepository(), TestHelper.GetAppConfiguration());
        }

        /// <summary>
        /// Creates and returns a <see cref="SymbolDataService"/> instance.
        /// This service is configured with a Binance REST client, a repository, and the application configuration,
        /// suitable for managing and fetching symbol-related data.
        /// </summary>
        /// <returns>A new <see cref="SymbolDataService"/> instance.</returns>
        public static SymbolDataService GetSymbolDataService()
        {
            
            return new SymbolDataService(TestHelper.GetBinanceClient(), GetRepository(), TestHelper.GetAppConfiguration());
        }

        /// <summary>
        /// Generates and returns a default <see cref="AppConfiguration"/> object for testing.
        /// This configuration includes a hardcoded test data path and dummy API credentials for various exchanges.
        /// </summary>
        /// <returns>A new <see cref="AppConfiguration"/> object populated with test data.</returns>
        public static AppConfiguration GetAppConfiguration()
        {
            var c = new AppConfiguration
            {
                DataPath = GetDataPath(),
                IsOfflineMode = false,
                ApiCredentials = new List<ApiCredential>
                {
                    new ApiCredential( ExchangeEnum.Binance, "Key", "Secret", null),
                    new ApiCredential( ExchangeEnum.Bybit, "Key", "Secret", null),
                    new ApiCredential( ExchangeEnum.OKX, "Key", "Secret", "Pass Phrase"),
                    new ApiCredential( ExchangeEnum.Bitget, "Key", "Secret", "Pass Phrase")

                }
            };

            return c;
        }

        /// <summary>
        /// Provides the hardcoded file path used for test data storage.
        /// </summary>
        /// <returns>A string representing the absolute path to the test data directory.</returns>
        public static string GetDataPath()
        {
            return @$"C:\Daten\TradingTool\Data";
        }

        /// <summary>
        /// Deserializes JSON data from a specified file into an object of the given type.
        /// </summary>
        /// <typeparam name="T">The type of object to deserialize the file content into.</typeparam>
        /// <param name="filePath">The full path to the JSON file to load.</param>
        /// <returns>An object of type <typeparamref name="T"/> deserialized from the file content.</returns>
        /// <exception cref="System.IO.FileNotFoundException">Thrown if the specified <paramref name="filePath"/> does not exist.</exception>
        /// <exception cref="Newtonsoft.Json.JsonSerializationException">Thrown if the file content cannot be deserialized into type <typeparamref name="T"/>.</exception>
        public static T LoadFile<T>(string filePath)
        {
            using (StreamReader file = File.OpenText(filePath))
            {
                var json = file.ReadToEnd();
                var data = JsonSerializer.Deserialize<T>(json);
                return data == null ? default(T) : data;
            }
        }

        /// <summary>
        /// Serializes an object to JSON format and saves it to a specified file.
        /// The JSON output is formatted with indentation for readability.
        /// </summary>
        /// <typeparam name="T">The type of the object to serialize.</typeparam>
        /// <param name="data">The object to serialize and save.</param>
        /// <param name="filePath">The full path to the file where the JSON data will be saved.</param>
        /// <exception cref="System.UnauthorizedAccessException">Thrown if the user does not have permission to write to the specified <paramref name="filePath"/>.</exception>
        /// <exception cref="System.IO.DirectoryNotFoundException">Thrown if the directory specified in <paramref name="filePath"/> does not exist.</exception>
        public static void SaveFile<T>( T data, string filePath) 
        {
            var jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true
            };

            var json = JsonSerializer.Serialize(data, jsonOptions);
            File.WriteAllText(filePath, json);
        }

        /// <summary>
        /// Creates and returns an instance of <see cref="IRepositoryService"/> configured with the test data path.
        /// </summary>
        /// <returns>A new <see cref="IRepositoryService"/> instance.</returns>
        public static IRepositoryService GetRepository()
        {
            return new RepositoryService(new DomainModel.AppConfiguration { DataPath = GetDataPath() });
        }
    }
}

