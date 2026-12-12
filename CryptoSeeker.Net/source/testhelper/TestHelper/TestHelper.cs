using Mko.Cryptoseeker.Contracts;
using Mko.Cryptoseeker.Services.RepositoryService;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Services.TickerService;
using System.Text.Json;
using Mko.CryptoSeeker.Services.CryptoManagerClient;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Auth;


/// <summary>
/// Provides a collection of static helper methods primarily designed for testing purposes
/// within the CryptoSeeker application. This includes methods for initializing application configuration,
/// logging into the CryptoManager server for live tests, and facilitating data loading, saving, and
/// service setup for tests.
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
        /// Logs into the CryptoManager server using CRYPTOMANAGER_EMAIL/CRYPTOMANAGER_PASSWORD (same
        /// environment variables the Console app uses) and returns a ready-to-use API client. These tests
        /// are live/manual integration tests against a real server (same spirit as the server's own
        /// *.LiveTests projects) - there's nothing to mock against here.
        /// </summary>
        public static CryptoManagerRestClient GetApiClient()
        {
            var authStore = new EnvironmentVariableAuthStore();
            var httpClient = new HttpClient { BaseAddress = new Uri(GetAppConfiguration().ServerUrl) };
            var apiClient = new CryptoManagerRestClient(httpClient, authStore);

            var credentials = authStore.GetCredentialsAsync().GetAwaiter().GetResult()
                ?? throw new InvalidOperationException("CRYPTOMANAGER_EMAIL/CRYPTOMANAGER_PASSWORD must be set to run live tests against the CryptoManager server.");

            var login = apiClient.LoginAsync(credentials.Email, credentials.Password).GetAwaiter().GetResult();
            if (!login.Success)
                throw new InvalidOperationException($"CryptoManager login failed: {login.Errors.FirstOrDefault()?.Message}");

            return apiClient;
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
        /// Creates and returns a fully configured <see cref="SpotDataService"/> instance, backed by the
        /// CryptoManager server (which itself talks to whichever exchanges the logged-in test account has
        /// API keys for).
        /// </summary>
        /// <returns>A new <see cref="SpotDataService"/> instance.</returns>
        public static SpotDataService GetSpotDataService()
        {
            var apiClient = GetApiClient();
            var webSocketClient = new CryptoManagerWebSocketClient(new Uri(GetAppConfiguration().ServerUrl), new EnvironmentVariableAuthStore());
            return new SpotDataService(apiClient, webSocketClient, GetRepository(), TestHelper.GetAppConfiguration());
        }

        /// <summary>
        /// Creates and returns a <see cref="SymbolDataService"/> instance backed by the CryptoManager server.
        /// </summary>
        /// <returns>A new <see cref="SymbolDataService"/> instance.</returns>
        public static SymbolDataService GetSymbolDataService()
        {
            return new SymbolDataService(GetApiClient(), GetRepository(), TestHelper.GetAppConfiguration());
        }

        /// <summary>
        /// Generates and returns a default <see cref="AppConfiguration"/> object for testing.
        /// This configuration includes a hardcoded test data path and the local CryptoManager server URL.
        /// </summary>
        /// <returns>A new <see cref="AppConfiguration"/> object populated with test data.</returns>
        public static AppConfiguration GetAppConfiguration()
        {
            var c = new AppConfiguration
            {
                DataPath = GetDataPath(),
                IsOfflineMode = false,
                ServerUrl = Environment.GetEnvironmentVariable("CRYPTOMANAGER_SERVER_URL") ?? "https://localhost:7098",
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
