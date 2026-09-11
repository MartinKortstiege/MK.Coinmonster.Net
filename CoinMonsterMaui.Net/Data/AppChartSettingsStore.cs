using CryptoManager.Net.Charts.Abstractions;

namespace CoinMonsterMaui.Net.Data
{
    /// <summary>
    /// Persists the last-used symbol/timeframe/indicator toggles into the shared AppConfiguration singleton's
    /// <see cref="AppConfiguration.ChartSettings"/> field, which AppConfiguration itself then writes to the
    /// single AppSettings.json file - on explicit user request to keep all settings (including chart
    /// settings) in one file instead of a separate chartsettings.json, ahead of a future in-app settings UI.
    /// </summary>
    public class AppChartSettingsStore : IChartSettingsStore
    {
        private readonly AppConfiguration _config;

        public AppChartSettingsStore(AppConfiguration config)
        {
            _config = config;
        }

        public Task<ChartSettingsSnapshot?> LoadAsync() => Task.FromResult(_config.ChartSettings);

        public Task SaveAsync(ChartSettingsSnapshot snapshot)
        {
            _config.ChartSettings = snapshot;
            return _config.SaveAsync();
        }
    }
}
