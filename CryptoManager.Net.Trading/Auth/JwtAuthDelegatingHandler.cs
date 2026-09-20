using CryptoManager.Net.Trading.Models;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CryptoManager.Net.Trading.Auth;

/// <summary>
/// Ported near-verbatim from CryptoSeeker.Net's JwtAuthDelegatingHandler (Mko.CryptoSeeker.Services.
/// CryptoManagerClient.Internal), already proven working there for a MAUI client of this same server.
/// Attaches the stored JWT as a Bearer token to every request and, on a 401, tries once to recover via a
/// cookie-based refresh (POST users/refresh - see IAuthStore.SupportsRefreshCookie) - then retries the
/// original request. The refresh call itself goes through base.SendAsync, i.e. straight to the inner
/// handler, so it never re-enters this logic.
/// </summary>
public class JwtAuthDelegatingHandler(IAuthStore authStore, Uri baseAddress) : DelegatingHandler
{
    private static readonly JsonSerializerOptions JsonOptions = BuildJsonOptions();

    private static JsonSerializerOptions BuildJsonOptions()
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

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
            Content = JsonContent.Create(new TradingLoginRequest(credentials.Value.Email, credentials.Value.Password), options: JsonOptions)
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

    private static async Task<ServerApiResult<TradingUser>?> ReadResultAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<ServerApiResult<TradingUser>>(JsonOptions, ct);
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
