using System.Net.Http.Json;
using System.Text.Json;

namespace CryptoManager.Net.Signals.SignalSimulator
{
    /// <summary>Thin wrapper over the app's own public HTTP API - logs in like a real user and drives
    /// /signals/manual/{sourceId} the same way a browser session would, rather than reaching into the
    /// server's internals. Matches AuthMiddleware's Authorization: Bearer &lt;jwt&gt; scheme.</summary>
    public class SignalApiClient
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        private readonly HttpClient _http;

        public SignalApiClient(string baseUrl)
        {
            _http = new HttpClient { BaseAddress = new Uri(baseUrl) };
        }

        public async Task LoginAsync(string email, string password, CancellationToken ct)
        {
            var response = await _http.PostAsJsonAsync("users/login", new LoginRequest(email, password), JsonOptions, ct);
            response.EnsureSuccessStatusCode();

            var result = await response.Content.ReadFromJsonAsync<ApiResult<LoginResponseData>>(JsonOptions, ct);
            if (result?.Success != true || string.IsNullOrEmpty(result.Data?.Jwt))
                throw new InvalidOperationException("Login failed - check --email/--password.");

            _http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", result.Data.Jwt);
        }

        /// <summary>Returns (Success, ErrorMessage) - ErrorMessage is null on success.</summary>
        public async Task<(bool Success, string? Error)> PostManualSignalAsync(int sourceId, PostManualSignalRequest request, CancellationToken ct)
        {
            try
            {
                var response = await _http.PostAsJsonAsync($"signals/manual/{sourceId}", request, JsonOptions, ct);
                var result = await response.Content.ReadFromJsonAsync<ApiResult<object>>(JsonOptions, ct);
                if (result?.Success == true)
                    return (true, null);
                return (false, $"HTTP {(int)response.StatusCode}, success={result?.Success}");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        public async Task<IReadOnlyList<ApiSignalPositionSlim>> GetPositionsAsync(int groupId, int childApiKeyId, CancellationToken ct)
        {
            var response = await _http.GetAsync($"signal/groups/{groupId}/positions?childApiKeyId={childApiKeyId}", ct);
            if (!response.IsSuccessStatusCode)
                return [];

            var result = await response.Content.ReadFromJsonAsync<ApiResult<List<ApiSignalPositionSlim>>>(JsonOptions, ct);
            return result?.Data ?? [];
        }
    }
}
