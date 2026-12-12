using CryptoManager.Net.Charts.Abstractions;

namespace CoinMonsterMaui.Net.Data
{
    /// <summary>
    /// Persists OrderPanel's RuleSet/OrderPanelFieldLayout into the shared AppConfiguration singleton's
    /// <see cref="AppConfiguration.OrderPanelSettings"/> field - same "one AppSettings.json, not a separate
    /// file" pattern as <see cref="AppChartSettingsStore"/>.
    /// </summary>
    public class AppOrderPanelSettingsStore : IOrderPanelSettingsStore
    {
        private readonly AppConfiguration _config;

        public AppOrderPanelSettingsStore(AppConfiguration config)
        {
            _config = config;
        }

        public Task<OrderPanelSettingsSnapshot?> LoadAsync() => Task.FromResult(_config.OrderPanelSettings);

        public Task SaveAsync(OrderPanelSettingsSnapshot snapshot)
        {
            _config.OrderPanelSettings = snapshot;
            return _config.SaveAsync();
        }
    }
}
