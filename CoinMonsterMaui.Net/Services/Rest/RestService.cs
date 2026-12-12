using CoinMonsterMaui.Net.Models;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoinMonsterMaui.Net.Services.Rest
{
    /// <summary>
    /// Own copy of CryptoManager.Net.UI's Services/Rest/RestService.cs, trimmed to what v1 needs: every
    /// endpoint this app calls (symbols, klines) is [AllowAnonymous] on the server, so the JWT/token-refresh
    /// branches that class carries were dropped entirely rather than ported unused - there's no login/auth
    /// in this app yet (see the plan's Context section for why).
    /// </summary>
    public abstract class RestService
    {
        protected readonly HttpClient _httpClient;
        protected readonly JsonSerializerOptions _jsonOptions;

        protected RestService(HttpClient httpClient)
        {
            _httpClient = httpClient;
            _jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            _jsonOptions.Converters.Add(new JsonStringEnumConverter());
        }

        protected async Task GetAsync<T>(string path, Func<T, Task> onSuccess, Func<string, Task> onError, Dictionary<string, string>? parameters = null)
        {
            var uri = path + (parameters?.Count > 0 == true ? "?" + string.Join("&", parameters.Select(x => x.Key + "=" + x.Value)) : "");

            try
            {
                var result = await _httpClient.GetAsync(uri);
                ApiResult<T>? data = null;
                if (result.IsSuccessStatusCode || result.StatusCode == System.Net.HttpStatusCode.InternalServerError)
                {
                    data = await result.Content.ReadFromJsonAsync<ApiResult<T>>(_jsonOptions);
                }

                if (data == null)
                {
                    await Fail(uri, onError, $"HTTP {(int)result.StatusCode}");
                }
                else if (!data.Success)
                {
                    await Fail(uri, onError, data.Errors.FirstOrDefault()?.Message ?? "Unknown error");
                }
                else
                {
                    await onSuccess(data.Data!);
                }
            }
            catch (Exception ex)
            {
                // Broad catch is deliberate here: this is a network I/O boundary (DNS/TLS/connect failures,
                // timeouts, and unexpected response bodies all surface as different exception types across
                // Android/iOS/Windows handlers) - swallowing any of them without at least logging previously
                // left a REST failure indistinguishable from "nothing to show" (reported live: an empty
                // chart with no error anywhere). Debug.WriteLine always fires regardless of what the
                // specific onError callback does, so a failure is never silent again.
                await Fail(uri, onError, ex.Message);
            }
        }

        protected async Task GetPageAsync<T>(string path, Func<Page<T>, Task> onSuccess, Func<string, Task> onError, Dictionary<string, string>? parameters = null)
        {
            var uri = path + (parameters?.Count > 0 == true ? "?" + string.Join("&", parameters.Select(x => x.Key + "=" + x.Value)) : "");

            try
            {
                var result = await _httpClient.GetAsync(uri);
                ApiResultPaged<IEnumerable<T>>? data = null;
                if (result.IsSuccessStatusCode || result.StatusCode == System.Net.HttpStatusCode.InternalServerError)
                {
                    data = await result.Content.ReadFromJsonAsync<ApiResultPaged<IEnumerable<T>>>(_jsonOptions);
                }

                if (data == null)
                {
                    await Fail(uri, onError, $"HTTP {(int)result.StatusCode}");
                }
                else if (!data.Success)
                {
                    await Fail(uri, onError, data.Errors.FirstOrDefault()?.Message ?? "Unknown error");
                }
                else
                {
                    await onSuccess(new Page<T>(data.Data!, data.Total ?? 0));
                }
            }
            catch (Exception ex)
            {
                await Fail(uri, onError, ex.Message);
            }
        }

        private static async Task Fail(string uri, Func<string, Task> onError, string message)
        {
            Debug.WriteLine($"[RestService] {uri} failed: {message}");
            await onError(message);
        }
    }
}
