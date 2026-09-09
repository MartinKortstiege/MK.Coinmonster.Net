using System.Diagnostics;
using System.Text.Json;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Configuration for the app.
    /// </summary>
    public class AppConfiguration
    {
        /// <summary>
        /// Root path for data files.
        /// </summary>
        public string DataPath { get; set; }

        /// <summary>
        /// Root path for test data files.
        /// </summary>
        public string DataPathTest { get; set; }
        
        /// <summary>
        /// Formerly the list of per-exchange API credentials used to talk to exchanges directly. Replaced by
        /// <see cref="ServerUrl"/> now that the CryptoManager server holds API keys centrally. Kept (not
        /// removed) purely so an old config file that still has this field deserializes without error.
        /// </summary>
        [Obsolete("Replaced by ServerUrl - the CryptoManager server now holds API keys centrally.")]
        public List<ApiCredential> ApiCredentials { get; set; } = new List<ApiCredential>();

        /// <summary>
        /// Base URL of the CryptoManager server that now backs all exchange/market-data access (see the
        /// CryptoSeeker/CryptoManager integration feature).
        /// </summary>
        public string ServerUrl { get; set; } = "https://localhost:7300";

        /// <summary>
        /// If true, the app will run in offline mode. Default is false.
        /// </summary>
        public bool IsOfflineMode { get; set; } = false;

        /// <summary>
        /// Cryptocurrency that is set as the currency for the program e.g. USDT
        /// </summary>
        public string ExchangeCurrency { get; set; } = "USDT";


        /// <summary>
        /// Load the app configuration from file.
        /// </summary>
        /// <returns>Instance of AppConfiguration</returns>
        public static AppConfiguration LoadAppConfiguration()
        {
            var appDataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mko.CryptoSeeker");

            if (!Directory.Exists(appDataPath))
            {
                Directory.CreateDirectory(appDataPath);
            }
            var filePath = Path.Combine(appDataPath, "Mko.CryptoSeeker.json");
            Debug.WriteLine($"App Config: {filePath}");
            if (File.Exists(filePath))
            {
                using (StreamReader file = File.OpenText(filePath))
                {
                    var json = file.ReadToEnd();
                    var data = JsonSerializer.Deserialize<AppConfiguration>(json);
                    if (data == null)
                    {
                        return new AppConfiguration { DataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mko.CryptoSeeker", "Data") };
                    }
                    Debug.WriteLine($"Data Path: {data.DataPath}");
                    if (data.DataPath.Contains("%AppData%"))
                    {
                        data.DataPath = data.DataPath.Replace("%AppData%", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
                    }

                    if (string.IsNullOrWhiteSpace(data.ServerUrl))
                    {
                        data.ServerUrl = "https://localhost:7300";
                    }

                    Debug.WriteLine($"Data Path: {data.DataPath}");
                    return data;
                }

            }

            return new AppConfiguration { DataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mko.CryptoSeeker", "Data") };
        }
    }
}