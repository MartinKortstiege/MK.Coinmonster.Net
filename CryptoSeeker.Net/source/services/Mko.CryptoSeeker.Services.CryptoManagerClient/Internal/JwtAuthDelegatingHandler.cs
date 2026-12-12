using Mko.CryptoSeeker.Services.CryptoManagerClient.Auth;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Dto;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Dto.Requests;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Mko.CryptoSeeker.Services.CryptoManagerClient.Internal
{
    /// <summary>
    /// Attaches the stored JWT as a Bearer token to every request and, on a 401 (only possible for a
    /// non-AllowAnonymous endpoint - see the server's AuthMiddleware), tries once to recover: a cookie-based
    /// refresh where supported (MAUI), otherwise a fresh login from stored credentials (Console) - then
    /// retries the original request. Login/refresh calls themselves go through <c>base.SendAsync</c>, i.e.
    /// straight to the inner handler, so they never re-enter this logic.
    /// </summary>
    public class JwtAuthDelegatingHandler(ICryptoManagerAuthStore authStore, Uri baseAddress) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var jwt = await authStore.GetJwtAsync();
            if (!string.IsNullOrEmpty(jwt))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);

            byte[]? bufferedContent = null;
            if (request.Content != null)
                bufferedContent = await request.Content.ReadAsByteArrayAsync(ct);

            var response = await base.SendAsync(request, ct);
            if (response.StatusCode != HttpStatusCode.Unauthorized)
                return response;

            var newJwt = await ReauthenticateAsync(ct);
            if (newJwt == null)
                return response;

            response.Dispose();
            var retryRequest = CloneRequest(request, bufferedContent);
            retryRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", newJwt);
            return await base.SendAsync(retryRequest, ct);
        }

        private async Task<string?> ReauthenticateAsync(CancellationToken ct)
        {
            if (authStore.SupportsRefreshCookie)
            {
                using var refreshRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(baseAddress, "users/refresh"));
                using var refreshResponse = await base.SendAsync(refreshRequest, ct);
                var refreshResult = await ReadResultAsync(refreshResponse, ct);
                if (refreshResult?.Success == true && refreshResult.Data != null)
                {
                    await authStore.SetJwtAsync(refreshResult.Data.Jwt);
                    return refreshResult.Data.Jwt;
                }
            }

            var credentials = await authStore.GetCredentialsAsync();
            if (credentials == null)
                return null;

            using var loginRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(baseAddress, "users/login"))
            {
                Content = JsonContent.Create(new LoginRequest { Email = credentials.Value.Email, Password = credentials.Value.Password }, options: CryptoManagerJson.Options)
            };
            using var loginResponse = await base.SendAsync(loginRequest, ct);
            var loginResult = await ReadResultAsync(loginResponse, ct);
            if (loginResult?.Success == true && loginResult.Data != null)
            {
                await authStore.SetJwtAsync(loginResult.Data.Jwt);
                return loginResult.Data.Jwt;
            }

            return null;
        }

        private static async Task<ApiResult<ApiUser>?> ReadResultAsync(HttpResponseMessage response, CancellationToken ct)
        {
            if (!response.IsSuccessStatusCode)
                return null;

            return await response.Content.ReadFromJsonAsync<ApiResult<ApiUser>>(CryptoManagerJson.Options, ct);
        }

        private static HttpRequestMessage CloneRequest(HttpRequestMessage original, byte[]? bufferedContent)
        {
            var clone = new HttpRequestMessage(original.Method, original.RequestUri);
            foreach (var header in original.Headers)
                clone.Headers.TryAddWithoutValidation(header.Key, header.Value);

            if (bufferedContent != null)
            {
                clone.Content = new ByteArrayContent(bufferedContent);
                if (original.Content != null)
                    foreach (var header in original.Content.Headers)
                        clone.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            return clone;
        }
    }
}
