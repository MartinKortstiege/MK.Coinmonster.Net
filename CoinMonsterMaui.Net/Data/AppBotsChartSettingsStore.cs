using CryptoManager.Net.Charts.Abstractions;

namespace CoinMonsterMaui.Net.Data
{
    /// <summary>Same as <see cref="AppChartSettingsStore"/>, but for the DCA-bot page's chart - kept in
    /// <see cref="AppConfiguration.BotsChartSettings"/> so the two chart pages don't overwrite each other's
    /// symbol/interval/layout.</summary>
    public class AppBotsChartSettingsStore : IChartSettingsStore
    {
        private readonly AppConfiguration _config;

        public AppBotsChartSettingsStore(AppConfiguration config)
        {
            _config = config;
        }

        /// <summary>The first visit starts from the Markets chart's state (symbol, interval, indicator choice,
        /// watchlist width - the TradingChartPage defaults clipped the watchlist columns, seen live); from the first
        /// save on the bot page keeps its own.</summary>
        public Task<ChartSettingsSnapshot?> LoadAsync() => Task.FromResult(_config.BotsChartSettings ?? _config.ChartSettings);

        public Task SaveAsync(ChartSettingsSnapshot snapshot)
        {
            _config.BotsChartSettings = snapshot;
            return _config.SaveAsync();
        }
    }
}
