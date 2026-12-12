using Mko.CryptoSeeker.Services.CryptoManagerClient.Auth;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Dto;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Dto.Requests;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Internal;
using System.Net.Http.Json;
using System.Text.Json;

namespace Mko.CryptoSeeker.Services.CryptoManagerClient
{
    /// <summary>
    /// Typed REST client for the CryptoManager server API. <see cref="HttpClient.BaseAddress"/> is expected
    /// to already be set by the caller (DI's AddHttpClient in MAUI, manual construction in Console).
    /// </summary>
    public class CryptoManagerRestClient(HttpClient httpClient, ICryptoManagerAuthStore authStore) : IDisposable
    {
        public async Task<ApiResult<ApiUser>> LoginAsync(string email, string password, CancellationToken ct = default)
        {
            using var content = JsonContent.Create(new LoginRequest { Email = email, Password = password }, options: CryptoManagerJson.Options);
            using var response = await SendWithLocalhostFallbackAsync(HttpMethod.Post, "users/login", content, ct);
            var result = await ReadAsync<ApiResult<ApiUser>>(response, ct);
            if (result.Success && result.Data != null)
                await authStore.SetJwtAsync(result.Data.Jwt);
            return result;
        }

        public async Task<ApiResult<ApiUser>> RefreshAsync(CancellationToken ct = default)
        {
            var response = await httpClient.PostAsync("users/refresh", null, ct);
            var result = await ReadAsync<ApiResult<ApiUser>>(response, ct);
            if (result.Success && result.Data != null)
                await authStore.SetJwtAsync(result.Data.Jwt);
            return result;
        }

        public async Task<ApiResult> LogoutAsync(CancellationToken ct = default)
        {
            var response = await httpClient.PostAsync("users/logout", null, ct);
            var result = await ReadAsync<ApiResult>(response, ct);
            await authStore.SetJwtAsync(null);
            return result;
        }

        public async Task<ApiResult<IEnumerable<ApiKline>>> GetKlinesAsync(
            string symbolId,
            string interval,
            DateTime? startTime = null,
            DateTime? endTime = null,
            int? limit = null,
            CancellationToken ct = default)
        {
            var query = new QueryStringBuilder()
                .Add("symbolId", symbolId)
                .Add("interval", interval)
                .Add("startTime", startTime?.ToString("O"))
                .Add("endTime", endTime?.ToString("O"))
                .Add("limit", limit?.ToString());

            using var response = await SendWithLocalhostFallbackAsync(HttpMethod.Get, $"Klines{query}", null, ct);
            return await ReadAsync<ApiResult<IEnumerable<ApiKline>>>(response, ct);
        }

        /// <summary>
        /// Fetches one TradingView indicator from the server.
        /// </summary>
        /// <remarks>
        /// The server owns the TradingView session, so the credentials live in exactly one process and the
        /// web UI, the MAUI app and this POC all see identical values. See
        /// doc/TradingView-Indikatoren-POC-Plan.md.
        /// </remarks>
        /// <param name="symbol">Fully qualified TradingView symbol, e.g. "BINANCE:BTCUSDT".</param>
        /// <param name="interval">"1h", "4h", "1d" - or a TradingView resolution such as "60".</param>
        /// <param name="pineId">Script id, e.g. "STD;RSI" or "PUB;&lt;hash&gt;".</param>
        /// <param name="pineVersion">Script version, or null for the latest one.</param>
        /// <param name="bars">How many candles to load.</param>
        public async Task<ApiResult<ApiTradingViewStudy>> GetTradingViewStudyAsync(
            string symbol,
            string interval,
            string pineId,
            string? pineVersion = null,
            int? bars = null,
            CancellationToken ct = default)
        {
            var query = new QueryStringBuilder()
                .Add("symbol", symbol)
                .Add("interval", interval)
                .Add("pineId", pineId)
                .Add("pineVersion", pineVersion)
                .Add("bars", bars?.ToString());

            using var response = await SendWithLocalhostFallbackAsync(HttpMethod.Get, $"TradingView/study{query}", null, ct);
            return await ReadAsync<ApiResult<ApiTradingViewStudy>>(response, ct);
        }

        public async Task<ApiResultPaged<IEnumerable<ApiSymbol>>> GetSymbolsAsync(string? exchange = null, CancellationToken ct = default)
        {
            var query = string.IsNullOrEmpty(exchange) ? string.Empty : $"?exchange={Uri.EscapeDataString(exchange)}";
            var response = await httpClient.GetAsync($"Symbols{query}", ct);
            return await ReadAsync<ApiResultPaged<IEnumerable<ApiSymbol>>>(response, ct);
        }

        public async Task<ApiResult<ApiSymbol>> GetSymbolAsync(string symbolId, CancellationToken ct = default)
        {
            var response = await httpClient.GetAsync($"Symbols/{Uri.EscapeDataString(symbolId)}", ct);
            return await ReadAsync<ApiResult<ApiSymbol>>(response, ct);
        }

        public async Task<ApiResultPaged<IEnumerable<ApiBalance>>> GetBalancesAsync(string? exchange = null, int pageSize = 100, CancellationToken ct = default)
        {
            var query = new QueryStringBuilder()
                .Add("exchange", exchange)
                .Add("pageSize", pageSize.ToString());

            var response = await httpClient.GetAsync($"Balances/exchange{query}", ct);
            return await ReadAsync<ApiResultPaged<IEnumerable<ApiBalance>>>(response, ct);
        }

        public async Task<ApiResultPaged<IEnumerable<ApiOrder>>> GetOpenOrdersAsync(string? exchange = null, string? baseAsset = null, string? quoteAsset = null, int pageSize = 100, CancellationToken ct = default)
            => await GetOrdersAsync("orders/open", exchange, baseAsset, quoteAsset, pageSize, ct);

        public async Task<ApiResultPaged<IEnumerable<ApiOrder>>> GetClosedOrdersAsync(string? exchange = null, string? baseAsset = null, string? quoteAsset = null, int pageSize = 100, CancellationToken ct = default)
            => await GetOrdersAsync("orders/closed", exchange, baseAsset, quoteAsset, pageSize, ct);

        private async Task<ApiResultPaged<IEnumerable<ApiOrder>>> GetOrdersAsync(string path, string? exchange, string? baseAsset, string? quoteAsset, int pageSize, CancellationToken ct)
        {
            var query = new QueryStringBuilder()
                .Add("exchange", exchange)
                .Add("baseAsset", baseAsset)
                .Add("quoteAsset", quoteAsset)
                .Add("pageSize", pageSize.ToString());

            var response = await httpClient.GetAsync($"{path}{query}", ct);
            return await ReadAsync<ApiResultPaged<IEnumerable<ApiOrder>>>(response, ct);
        }

        public async Task<ApiResultPaged<IEnumerable<ApiUserTrade>>> GetTradesAsync(string? symbolId = null, int pageSize = 100, CancellationToken ct = default)
        {
            var query = new QueryStringBuilder()
                .Add("symbolId", symbolId)
                .Add("pageSize", pageSize.ToString());

            var response = await httpClient.GetAsync($"Trades{query}", ct);
            return await ReadAsync<ApiResultPaged<IEnumerable<ApiUserTrade>>>(response, ct);
        }

        private async Task<HttpResponseMessage> SendWithLocalhostFallbackAsync(HttpMethod method, string relativePath, HttpContent? content, CancellationToken ct)
        {
            byte[]? payload = null;
            if (content != null)
            {
                payload = await content.ReadAsByteArrayAsync(ct);
            }

            HttpResponseMessage? fallbackResponse = null;
            Exception? lastException = null;

            foreach (var uri in BuildCandidateUris(relativePath))
            {
                try
                {
                    using var request = new HttpRequestMessage(method, uri);
                    if (payload != null)
                    {
                        request.Content = new ByteArrayContent(payload);
                        if (content != null)
                        {
                            foreach (var header in content.Headers)
                            {
                                request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                            }
                        }
                    }

                    var response = await httpClient.SendAsync(request, ct);
                    if (response.IsSuccessStatusCode)
                    {
                        fallbackResponse?.Dispose();
                        return response;
                    }

                    if (IsLikelyWrongEndpoint(response) && IsLocalhostUri(uri))
                    {
                        fallbackResponse?.Dispose();
                        fallbackResponse = response;
                        continue;
                    }

                    fallbackResponse?.Dispose();
                    return response;
                }
                catch (HttpRequestException ex)
                {
                    lastException = ex;
                }
            }

            if (fallbackResponse != null)
            {
                return fallbackResponse;
            }

            throw lastException ?? new HttpRequestException("No reachable localhost endpoint found.");
        }

        private IEnumerable<Uri> BuildCandidateUris(string relativePath)
        {
            var normalizedPath = relativePath.TrimStart('/');
            var candidatePaths = new[] { normalizedPath, $"api/{normalizedPath}" };

            var baseAddress = httpClient.BaseAddress;
            if (baseAddress == null)
            {
                foreach (var path in candidatePaths)
                {
                    yield return new Uri(path, UriKind.Relative);
                }
                yield break;
            }

            foreach (var path in candidatePaths)
            {
                yield return new Uri(baseAddress, path);
            }

            if (!IsLocalhostUri(baseAddress))
            {
                yield break;
            }

            var candidates = new[]
            {
                // Runtime deployment (Start-Runtime.ps1): server on 7300/5300, UI on 7301. 7300 is
                // HTTPS-only - "http://localhost:7300" doesn't have a listener at all, it's 5300 that
                // carries the HTTP binding. This previously meant none of these candidates could ever
                // reach the actual Runtime server, silently falling through to the UI host's 405s instead.
                "https://localhost:7300/",
                "http://localhost:5300/",
                "https://localhost:7301/",
                "https://localhost:7098/",
                "http://localhost:5253/"
            };

            foreach (var candidate in candidates)
            {
                var root = new Uri(candidate);
                if (root.Scheme == baseAddress.Scheme && root.Port == baseAddress.Port)
                {
                    continue;
                }

                foreach (var path in candidatePaths)
                {
                    yield return new Uri(root, path);
                }
            }
        }

        private static bool IsLikelyWrongEndpoint(HttpResponseMessage response)
            => response.StatusCode == System.Net.HttpStatusCode.NotFound
                || response.StatusCode == System.Net.HttpStatusCode.MethodNotAllowed;

        private static bool IsLocalhostUri(Uri uri)
            => uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("127.0.0.1");

        private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) where T : ApiResult, new()
        {
            var content = response.Content == null
                ? string.Empty
                : await response.Content.ReadAsStringAsync(ct);

            if (string.IsNullOrWhiteSpace(content))
            {
                return new T
                {
                    Success = false,
                    Errors =
                    [
                        new ApiError
                        {
                            Type = ErrorType.Unknown,
                            Message = $"Empty response from server ({(int)response.StatusCode} {response.ReasonPhrase})."
                        }
                    ]
                };
            }

            try
            {
                var result = JsonSerializer.Deserialize<T>(content, CryptoManagerJson.Options);
                if (result != null)
                {
                    return result;
                }
            }
            catch (JsonException ex)
            {
                var preview = content.Length > 400 ? content[..400] : content;
                return new T
                {
                    Success = false,
                    Errors =
                    [
                        new ApiError
                        {
                            Type = ErrorType.Unknown,
                            Message = $"Invalid server response ({(int)response.StatusCode} {response.ReasonPhrase}): {ex.Message}. Body: {preview}"
                        }
                    ]
                };
            }

            return new T
            {
                Success = false,
                Errors =
                [
                    new ApiError
                    {
                        Type = ErrorType.Unknown,
                        Message = $"Unexpected response from server ({(int)response.StatusCode} {response.ReasonPhrase})."
                    }
                ]
            };
        }

        public void Dispose() => httpClient.Dispose();
    }
}
