using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CoinMonsterMaui.Net.Auth;
using CryptoManager.Net.Trading;
using CryptoManager.Net.Trading.Auth;
using CryptoManager.Net.Trading.Models;
using Microsoft.AspNetCore.Components;

namespace CoinMonsterMaui.Net.Pages
{
    /// <summary>
    /// One settings page covering both ConnectionMode branches (see AppConfiguration.ConnectionMode's own
    /// doc comment) - Standalone's "connect an exchange directly" form and ServerAccount's login +
    /// API-key-selection flow. Kept as a single page rather than two routes since a user only ever cares
    /// about whichever mode is currently active.
    /// </summary>
    public partial class Account : ComponentBase
    {
        [Inject] private AppConfiguration AppConfig { get; set; } = default!;
        [Inject] private StandaloneApiKeyStore StandaloneKeyStore { get; set; } = default!;
        [Inject] private IAuthStore AuthStore { get; set; } = default!;
        [Inject] private IHttpClientFactory HttpClientFactory { get; set; } = default!;

        private static readonly JsonSerializerOptions JsonOptions = BuildJsonOptions();
        private static JsonSerializerOptions BuildJsonOptions()
        {
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            options.Converters.Add(new JsonStringEnumConverter());
            return options;
        }

        // Standalone form state
        private string _standaloneExchange = string.Empty;
        private string _standaloneEnvironment = "Live";
        private string _apiKey = string.Empty;
        private string _apiSecret = string.Empty;
        private string _apiPass = string.Empty;
        private string? _standaloneStatus;

        // ServerAccount form state
        private string _email = string.Empty;
        private string _password = string.Empty;
        private string? _serverError;
        private bool _busy;
        private bool _isLoggedIn;
        private Dictionary<int, string> _serverApiKeys = new();
        private Dictionary<int, string> _serverApiKeyExchangeById = new();
        private int? _selectedServerApiKeyId;

        /// <summary>Trimmed mirror of CryptoManager.Net.UI's ApiApiKey (Models/ApiModels/Response/ApiApiKey.cs)
        /// - only the fields needed to label the dropdown and remember which exchange the picked key trades
        /// on (see AppConfiguration.ServerApiKeyExchange).</summary>
        private class ServerApiKeyInfo
        {
            public int Id { get; set; }
            public string Name { get; set; } = string.Empty;
            public string Exchange { get; set; } = string.Empty;
        }

        protected override async Task OnInitializedAsync()
        {
            _standaloneExchange = AppConfig.StandaloneExchange ?? string.Empty;
            _standaloneEnvironment = AppConfig.StandaloneEnvironment;
            _selectedServerApiKeyId = AppConfig.ServerApiKeyId;

            var jwt = await AuthStore.GetJwtAsync();
            _isLoggedIn = !string.IsNullOrEmpty(jwt);
            if (_isLoggedIn)
                await LoadServerApiKeysAsync();
        }

        private async Task SetConnectionModeAsync(ConnectionMode mode)
        {
            AppConfig.ConnectionMode = mode;
            await AppConfig.SaveAsync();
        }

        private async Task SaveStandaloneAsync()
        {
            _standaloneStatus = null;
            if (string.IsNullOrWhiteSpace(_standaloneExchange) || string.IsNullOrWhiteSpace(_apiKey) || string.IsNullOrWhiteSpace(_apiSecret))
            {
                _standaloneStatus = "Börse, API-Key und Secret sind Pflichtfelder.";
                return;
            }

            await StandaloneKeyStore.SetAsync(_standaloneExchange.Trim(), _standaloneEnvironment.Trim(), _apiKey.Trim(), _apiSecret.Trim(), string.IsNullOrWhiteSpace(_apiPass) ? null : _apiPass.Trim());
            _apiKey = string.Empty;
            _apiSecret = string.Empty;
            _apiPass = string.Empty;
            _standaloneStatus = $"Verbunden mit {AppConfig.StandaloneExchange} ({AppConfig.StandaloneEnvironment}). Neustart der App, damit das Order-Panel die neue Verbindung nutzt.";
        }

        /// <summary>Back to "kein Konto" - Watchlist/Chart fall back to AppWatchlistProvider.DefaultExchange
        /// (Binance) again the next time they load, since EffectiveExchange only picks the Standalone
        /// exchange while StandaloneApiKeyConfigured is true.</summary>
        private async Task DisconnectStandaloneAsync()
        {
            await StandaloneKeyStore.ClearAsync();
            _standaloneExchange = string.Empty;
            _standaloneStatus = "Verbindung getrennt - Watchlist/Chart zeigen wieder Binance. Neustart der App, damit das Order-Panel das übernimmt.";
        }

        private async Task LoginAsync()
        {
            _busy = true;
            _serverError = null;
            try
            {
                var client = HttpClientFactory.CreateClient("CryptoManagerServer");
                var response = await client.PostAsJsonAsync("users/login", new TradingLoginRequest(_email, _password), JsonOptions);
                var result = await response.Content.ReadFromJsonAsync<ServerApiResult<TradingUser>>(JsonOptions);
                if (result?.Success != true || result.Data == null)
                {
                    _serverError = result?.Errors.FirstOrDefault()?.Message ?? "Login fehlgeschlagen";
                    return;
                }

                await AuthStore.SetJwtAsync(result.Data.Jwt);
                _isLoggedIn = true;
                _password = string.Empty;
                await LoadServerApiKeysAsync();
            }
            catch (Exception ex)
            {
                _serverError = ex.Message;
            }
            finally
            {
                _busy = false;
            }
        }

        private async Task LogoutAsync()
        {
            try
            {
                var client = HttpClientFactory.CreateClient("CryptoManagerServer");
                await client.PostAsync("users/logout", null);
            }
            catch
            {
                // Best effort - the local JWT is cleared regardless below.
            }

            await AuthStore.SetJwtAsync(null);
            _isLoggedIn = false;
            _serverApiKeys = new();
            _serverApiKeyExchangeById = new();
            _selectedServerApiKeyId = null;

            // Without this, AppWatchlistProvider.EffectiveExchange kept reporting the previously-picked
            // account's exchange after logout (it only checks whether ServerApiKeyExchange is set, not
            // whether the user is still actually logged in) - Watchlist/Chart never fell back to Binance.
            AppConfig.ServerApiKeyId = null;
            AppConfig.ServerApiKeyExchange = null;
            await AppConfig.SaveAsync();
        }

        private async Task LoadServerApiKeysAsync()
        {
            try
            {
                var client = HttpClientFactory.CreateClient("CryptoManagerServer");
                // Full list (with Exchange), not apikeys/configured's label-only dictionary - the exchange is
                // needed so the watchlist can filter to it (see AppConfiguration.ServerApiKeyExchange).
                var response = await client.GetAsync("apikeys?pageSize=200");
                var result = await response.Content.ReadFromJsonAsync<ServerApiResultPaged<IEnumerable<ServerApiKeyInfo>>>(JsonOptions);
                var apiKeys = result?.Data ?? [];
                _serverApiKeys = apiKeys.ToDictionary(x => x.Id, x => $"{x.Exchange} - {x.Name}");
                _serverApiKeyExchangeById = apiKeys.ToDictionary(x => x.Id, x => x.Exchange);
                _selectedServerApiKeyId ??= _serverApiKeys.Keys.FirstOrDefault();
            }
            catch (Exception ex)
            {
                _serverError = ex.Message;
            }
        }

        private async Task SaveServerApiKeySelectionAsync()
        {
            AppConfig.ServerApiKeyId = _selectedServerApiKeyId;
            AppConfig.ServerApiKeyExchange = _selectedServerApiKeyId.HasValue
                ? _serverApiKeyExchangeById.GetValueOrDefault(_selectedServerApiKeyId.Value)
                : null;
            await AppConfig.SaveAsync();
        }
    }
}
