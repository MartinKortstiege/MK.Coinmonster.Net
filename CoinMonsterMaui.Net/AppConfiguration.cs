using System.Text.Json;
using System.Text.Json.Serialization;
using CryptoManager.Net.Charts.Abstractions;

namespace CoinMonsterMaui.Net
{
    /// <summary>
    /// Own trimmed copy of CryptoSeeker.Net's AppConfiguration.cs pattern (DomainModel/AppConfiguration.cs) -
    /// just a server URL and a data folder for the SQLite candle cache, no ApiCredentials/offline-mode/JWT
    /// concerns since v1 has none of those.
    ///
    /// Also doubles as the single on-disk settings file (AppSettings.json) for the whole app - it used to be
    /// split across a never-actually-written config.json (this class) and a separately-written
    /// chartsettings.json (<see cref="Data.AppChartSettingsStore"/>'s <see cref="ChartSettingsSnapshot"/>), on
    /// explicit user request to unify them into one file ahead of a future in-app settings UI. This class is
    /// registered as a DI singleton, so <see cref="ChartSettings"/> living on it and being mutated by
    /// AppChartSettingsStore.SaveAsync naturally behaves like a read-modify-write of the combined file - no
    /// separate locking/merging needed, there's only ever one AppConfiguration instance.
    /// </summary>
    public class AppConfiguration
    {
        // Derived from Environment.SpecialFolder.ApplicationData at load time, not a user setting - excluded
        // from the JSON so a copied/edited AppSettings.json can never point the app at a stale folder.
        [JsonIgnore]
        public string DataPath { get; set; } = string.Empty;

        // The Android emulator's own loopback address is not the host machine's - "localhost" from inside
        // the emulator means the emulator itself, never the dev machine running the server. 10.0.2.2 is the
        // documented standard alias Android's emulator provides for that. A real device (or iOS/Windows)
        // needs the dev machine's actual LAN IP/hostname instead - not handled automatically here, override
        // via AppSettings.json's ServerUrl for that case.
#if ANDROID
        public string ServerUrl { get; set; } = "https://10.0.2.2:7300";
#else
        public string ServerUrl { get; set; } = "https://localhost:7300";
#endif

        /// <summary>
        /// Per-interval retention window (in days) that <see cref="Data.CandleCache"/> keeps for any one
        /// symbol - keyed by the same interval strings as <see cref="Data.ChartIntervals"/> ("1m", "5m", ...).
        /// Expressed in days rather than a raw candle count (the old <c>CandleCacheMaxPerInterval</c> shape)
        /// specifically so a user editing AppSettings.json can reason about "keep 2 days of 1-minute candles"
        /// directly, instead of having to work out what candle count that even corresponds to. 0 or negative
        /// means "never delete" (unbounded growth for that interval, on purpose); an interval missing from
        /// this dictionary falls back to <see cref="Data.CandleCache.DefaultRetentionDays"/>.
        /// </summary>
        public Dictionary<string, double> CandleCacheRetentionDays { get; set; } = new()
        {
            ["1m"] = 2,
            ["5m"] = 7,
            ["15m"] = 14,
            ["30m"] = 30,
            ["1h"] = 60,
            ["4h"] = 180,
            ["1d"] = 0,
        };

        /// <summary>
        /// How often (in days, 1-10000) the periodic cache-wide cleanup sweep in <see cref="Data.CandleCache"/>
        /// runs, checked once per app start against the last recorded run. 1 means "run it again on the
        /// first start of every day it hasn't already run"; any other value means "every N days". This is
        /// separate from <see cref="CandleCacheRetentionDays"/>'s own per-write trim (which already keeps
        /// each individual (symbol, interval) bounded as it's actively used) - this sweep additionally
        /// catches symbols not currently being viewed/updated and any interval whose configured limit was
        /// lowered since it was last written, neither of which the per-write trim alone would touch.
        /// </summary>
        public int CandleCacheCleanupIntervalDays { get; set; } = 1;

        /// <summary>
        /// Whether the app-shell's left navigation drawer is expanded - a plain UI convenience remembered
        /// across restarts (see MainLayout.razor's OnDrawerOpenChanged), independent of anything chart
        /// related.
        /// </summary>
        public bool SidebarOpen { get; set; } = true;

        /// <summary>
        /// The chart's last-used symbol/timeframe/indicator-visibility/pane-height state, persisted here by
        /// <see cref="Data.AppChartSettingsStore"/> so it lands in the same AppSettings.json instead of its
        /// own file. Null until the chart has saved at least once.
        /// </summary>
        public ChartSettingsSnapshot? ChartSettings { get; set; }

        private readonly SemaphoreSlim _saveLock = new(1, 1);
        private static readonly JsonSerializerOptions SaveOptions = new() { WriteIndented = true };

        public static AppConfiguration LoadAppConfiguration()
        {
            var appDataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CoinMonsterMaui.Net");
            if (!Directory.Exists(appDataPath))
            {
                Directory.CreateDirectory(appDataPath);
            }

            var filePath = Path.Combine(appDataPath, "AppSettings.json");
            if (File.Exists(filePath))
            {
                var json = File.ReadAllText(filePath);
                var data = JsonSerializer.Deserialize<AppConfiguration>(json);
                if (data != null)
                {
                    data.DataPath = appDataPath;
                    return data;
                }
            }

            var config = new AppConfiguration { DataPath = appDataPath };

            // One-time migration from the old two-file layout (config.json never actually existed - it was
            // never written - but chartsettings.json did) so switching to AppSettings.json doesn't silently
            // drop an existing chart-settings file from before this change.
            var legacyChartSettingsPath = Path.Combine(appDataPath, "chartsettings.json");
            if (File.Exists(legacyChartSettingsPath))
            {
                try
                {
                    var legacyJson = File.ReadAllText(legacyChartSettingsPath);
                    config.ChartSettings = JsonSerializer.Deserialize<ChartSettingsSnapshot>(legacyJson);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[AppConfiguration] Failed to migrate legacy chartsettings.json: {ex}");
                }
            }

            // Write the file immediately rather than waiting for the first chart-settings save (which used
            // to leave AppSettings.json/config.json missing until the user changed a chart symbol/interval,
            // reported live as "I can't find the settings file") - so it's there, editable, right after the
            // very first app start.
            try
            {
                File.WriteAllText(filePath, Serialize(config));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AppConfiguration] Failed to create AppSettings.json: {ex}");
            }

            return config;
        }

        public async Task SaveAsync()
        {
            await _saveLock.WaitAsync();
            try
            {
                var filePath = Path.Combine(DataPath, "AppSettings.json");
                await File.WriteAllTextAsync(filePath, Serialize(this));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AppConfiguration] Failed to save AppSettings.json: {ex}");
            }
            finally
            {
                _saveLock.Release();
            }
        }

        private static string Serialize(AppConfiguration config) => JsonSerializer.Serialize(config, SaveOptions);
    }
}
