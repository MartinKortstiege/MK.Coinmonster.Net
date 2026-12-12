using CryptoManager.Net.Trading;

namespace CoinMonsterMaui.Net.Auth
{
    /// <summary>
    /// Holds the Standalone-mode exchange API key/secret/pass in MAUI SecureStorage - never in
    /// AppSettings.json (see AppConfiguration.StandaloneExchange's own doc comment). Read lazily by
    /// DirectExchangeTradingClient's credentialsProvider delegate on every trading call, not cached in
    /// memory at startup, same "no eagerly-resolved secret" reasoning as JwtAuthDelegatingHandler's
    /// IAuthStore.GetJwtAsync.
    /// </summary>
    public class StandaloneApiKeyStore
    {
        private const string KeyKey = "standalone_api_key";
        private const string SecretKey = "standalone_api_secret";
        private const string PassKey = "standalone_api_pass";

        private readonly AppConfiguration _appConfig;

        public StandaloneApiKeyStore(AppConfiguration appConfig)
        {
            _appConfig = appConfig;
        }

        public async Task SetAsync(string exchange, string environment, string key, string secret, string? pass)
        {
            await SecureStorage.Default.SetAsync(KeyKey, key);
            await SecureStorage.Default.SetAsync(SecretKey, secret);
            if (string.IsNullOrEmpty(pass))
                SecureStorage.Default.Remove(PassKey);
            else
                await SecureStorage.Default.SetAsync(PassKey, pass);

            _appConfig.StandaloneExchange = exchange;
            _appConfig.StandaloneEnvironment = environment;
            _appConfig.StandaloneApiKeyConfigured = true;
            await _appConfig.SaveAsync();
        }

        /// <summary>Fully disconnects the Standalone exchange - clears the SecureStorage secret AND the
        /// AppConfiguration flags (StandaloneApiKeyConfigured/StandaloneExchange). Clearing only the secret
        /// (this method's own earlier, unused shape) left AppWatchlistProvider.EffectiveExchange still
        /// reporting the old exchange - it only checks StandaloneApiKeyConfigured/StandaloneExchange, not
        /// whether the secret is actually still present - so the watchlist/chart never actually fell back to
        /// AppWatchlistProvider.DefaultExchange (Binance) after a "disconnect".</summary>
        public async Task ClearAsync()
        {
            SecureStorage.Default.Remove(KeyKey);
            SecureStorage.Default.Remove(SecretKey);
            SecureStorage.Default.Remove(PassKey);

            _appConfig.StandaloneApiKeyConfigured = false;
            _appConfig.StandaloneExchange = null;
            await _appConfig.SaveAsync();
        }

        /// <summary>The credentialsProvider delegate DirectExchangeTradingClient is constructed with - null
        /// when no Standalone key has been configured yet (StandaloneApiKeyConfigured=false, or SecureStorage
        /// was cleared/reset outside the app, e.g. Android's "Clear data").</summary>
        public async Task<StandaloneApiCredentials?> GetCredentialsAsync(CancellationToken ct = default)
        {
            if (!_appConfig.StandaloneApiKeyConfigured || string.IsNullOrEmpty(_appConfig.StandaloneExchange))
                return null;

            var key = await SecureStorage.Default.GetAsync(KeyKey);
            var secret = await SecureStorage.Default.GetAsync(SecretKey);
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(secret))
                return null;

            var pass = await SecureStorage.Default.GetAsync(PassKey);
            return new StandaloneApiCredentials(_appConfig.StandaloneExchange, _appConfig.StandaloneEnvironment, key, secret, pass);
        }
    }
}
