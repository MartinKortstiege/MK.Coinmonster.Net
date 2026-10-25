using System.Text.Json;
using System.Text.Json.Serialization;
using CryptoManager.Net.Charts.Abstractions;

namespace CoinMonsterMaui.Net
{
    /// <summary>
    /// See doc/Architeture/CoinMonsterMaui-Trading-Modes.md - Standalone connects to one exchange directly
    /// with a locally-held API key (DirectExchangeTradingClient), ServerAccount logs into a
    /// CryptoManager.Net-Server account and trades through one of its server-side configured UserApiKeys
    /// (ServerTradingClient). Switching modes at runtime is deliberately not supported for this first pass
    /// (ITradingClient/HttpClient DI registrations are wired once in MauiProgram.CreateMauiApp()) - changing
    /// AppSettings.json's ConnectionMode takes effect on the next app start.
    /// </summary>
    public enum ConnectionMode
    {
        Standalone,
        ServerAccount
    }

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

        // "localhost"/Android's emulator-only 10.0.2.2 alias only ever resolve to the device itself, never
        // to the dev machine running the server - useless for debugging from a real device (e.g. a physical
        // Samsung tablet) over the LAN. CaptivaPro is this dev machine's own network hostname, resolvable
        // from any device on the same LAN (including this machine itself, so Windows/iOS-simulator/
        // MacCatalyst debugging keeps working too) - one default for every platform instead of an
        // Android-only special case. Still just a default: AppSettings.json's own ServerUrl always wins once
        // written, so a different network/device can override it there without touching this default.
        public string ServerUrl { get; set; } = "https://CaptivaPro:7300";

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

        /// <summary>The DCA-bot page's own chart state (<see cref="Data.AppBotsChartSettingsStore"/>) - separate from
        /// <see cref="ChartSettings"/> so working on a bot never moves the Markets chart's symbol/interval, and the
        /// bot page's collapsed watchlist stays there.</summary>
        public ChartSettingsSnapshot? BotsChartSettings { get; set; }

        /// <summary>"Verfügbar für die Bot-Nutzung" in stage 1: an editable backtest capital - the 100 % of the
        /// margin slider. Stage 2 takes the account's available futures margin from the server instead
        /// (ARCHITEKTUR §7.4).</summary>
        public decimal BotBacktestCapital { get; set; } = 1000m;

        /// <summary>The backtest assumptions of the DCA-bot panel (fees, slippage, funding, account equity, intrabar
        /// model) - user preferences, not part of a bot configuration; every run stores the ones it used.</summary>
        public CryptoManager.Net.Bots.Backtesting.BacktestSettings BotBacktestSettings { get; set; } = new();

        /// <summary>Height of the bot list under the chart on the DCA-bot page, dragged via its handle.</summary>
        public double BotListHeightPx { get; set; } = 260;

        /// <summary>OrderPanel's risk rules and SL/TP field layout, persisted here by
        /// <see cref="Data.AppOrderPanelSettingsStore"/> - unlike the per-coin order draft itself (which
        /// OrderPanel deliberately keeps in-memory only, resetting on app restart), these are the user's own
        /// personal preferences and explicitly DO survive a restart. Null until the panel has saved at
        /// least once.</summary>
        public OrderPanelSettingsSnapshot? OrderPanelSettings { get; set; }

        /// <summary>Which ITradingClient MauiProgram registers - see the ConnectionMode enum's own doc
        /// comment. Defaults to Standalone since that mode needs no server account at all.</summary>
        public ConnectionMode ConnectionMode { get; set; } = ConnectionMode.Standalone;

        /// <summary>Standalone mode only - which exchange/environment DirectExchangeTradingClient talks to.
        /// The API key/secret/pass themselves are NEVER stored here (or anywhere in AppSettings.json) -
        /// only in SecureStorage (see Auth/SecureStorageAuthStore.cs), same "secrets never in a plain config
        /// file" rule the architecture doc calls out. StandaloneApiKeyConfigured just lets the UI show
        /// "connected to X" without ever holding the secret itself.</summary>
        public string? StandaloneExchange { get; set; }
        public string StandaloneEnvironment { get; set; } = "Live";
        public bool StandaloneApiKeyConfigured { get; set; }

        /// <summary>ServerAccount mode only - which of the logged-in user's server-side UserApiKeys
        /// ServerTradingClient trades through (see CryptoManager.Net.Server's ApiKeysController/UserApiKey).
        /// Null until the user picks one after logging in.</summary>
        public int? ServerApiKeyId { get; set; }

        /// <summary>The chosen ServerApiKeyId's own Exchange (e.g. "Bybit") - stored alongside the id
        /// (rather than looked up again later) so AppWatchlistProvider can filter the watchlist/symbol list
        /// to the exchange the user is actually connected to/trading through, in both ConnectionMode
        /// branches (see AppWatchlistProvider.EffectiveExchange). Set together with ServerApiKeyId on the
        /// Account page.</summary>
        public string? ServerApiKeyExchange { get; set; }

        /// <summary>Optional features that can be switched on/off in AppSettings.json - see
        /// <see cref="AppFeatures"/>. Takes effect the next time the chart page opens.</summary>
        public AppFeatures Features { get; set; } = new();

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

    /// <summary>
    /// Feature switches, as their own "Features" block in AppSettings.json so they're easy to find and don't
    /// get mixed up with the chart's own persisted state.
    /// </summary>
    public class AppFeatures
    {
        /// <summary>
        /// Indicators computed by TradingView itself (currently the "Wellenanker"), fetched through the
        /// CryptoManager.Net server's TradingView bridge - see Services/ChartAdapters/
        /// AppTradingViewChartIndicators.cs. Off by default: it only works against a server that holds a
        /// logged-in TradingView session (tools/Update-TradingViewSession.ps1), and every symbol/interval
        /// switch costs a real TradingView round trip on that server. Off means no requests, no menu entry
        /// and no extra chart pane at all; the individual indicator can still be hidden via the chart's
        /// "Indikatoren" menu while this is on.
        /// </summary>
        public bool TradingViewIndicators { get; set; }
    }
}
