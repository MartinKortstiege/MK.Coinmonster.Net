using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace CryptoManager.Net.TradingView;

/// <summary>
/// Supplies the auth token every chart session has to open with, refreshing it when it ages out.
/// </summary>
/// <remarks>
/// Measured on a real session: the token is a JWT that lives for exactly four hours (iat 14:13 -> exp
/// 18:13). Storing one and reusing it would mean the bridge stops working the same afternoon it was set up.
///
/// The session cookies, on the other hand, last far longer - and TradingView's own chart page embeds a
/// freshly minted token in its HTML. So the cookies are the durable credential and the token is derived
/// from them on demand. That is also why the Playwright recorder is only needed when the cookies die, not
/// every four hours.
///
/// The same JWT carries the account's limits (max_studies 25, max_charts 8 on Premium), which is where the
/// deliberately halved values in <see cref="TradingViewOptions"/> come from.
/// </remarks>
public class TradingViewAuthTokenProvider
{
    private const string ChartUrl = "https://www.tradingview.com/chart/";

    /// <summary>The token is refreshed this far before it actually expires, so no request races the clock.</summary>
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);

    private static readonly Regex TokenRegex =
        new(@"""auth_token""\s*:\s*""(?<token>[^""]{20,})""", RegexOptions.Compiled);

    /// <summary>The client this type uses, so handler rotation stays with the factory.</summary>
    public const string HttpClientName = "tradingview-web";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptions<TradingViewOptions> _options;
    private readonly ILogger<TradingViewAuthTokenProvider> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1);

    private string? _token;
    private DateTime _expiresUtc = DateTime.MinValue;

    public TradingViewAuthTokenProvider(
        IHttpClientFactory httpClientFactory,
        IOptions<TradingViewOptions> options,
        ILogger<TradingViewAuthTokenProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _logger = logger;
    }

    /// <summary>Whether a token can be obtained at all.</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_options.Value.CookieHeader)
        || !string.IsNullOrWhiteSpace(_options.Value.AuthToken);

    /// <summary>
    /// Returns a token that is still valid, fetching a new one when the cached one is about to expire.
    /// </summary>
    /// <exception cref="TradingViewException">No credentials configured, or the cookies no longer work.</exception>
    public async Task<string> GetTokenAsync(CancellationToken ct)
    {
        if (_token is not null && DateTime.UtcNow < _expiresUtc - RefreshMargin)
            return _token;

        await _refreshLock.WaitAsync(ct);
        try
        {
            // Another caller may have refreshed while this one waited.
            if (_token is not null && DateTime.UtcNow < _expiresUtc - RefreshMargin)
                return _token;

            return await RefreshAsync(ct);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task<string> RefreshAsync(CancellationToken ct)
    {
        var cookieHeader = _options.Value.CookieHeader;

        if (string.IsNullOrWhiteSpace(cookieHeader))
        {
            // No cookies: fall back to a statically configured token. That works only until it expires -
            // four hours after it was recorded.
            var configured = _options.Value.AuthToken;
            if (string.IsNullOrWhiteSpace(configured))
                throw new TradingViewException(
                    "No TradingView credentials configured. Run tools/Update-TradingViewSession.ps1 to "
                    + "record a session.");

            Store(configured);

            if (DateTime.UtcNow >= _expiresUtc)
                throw new TradingViewException(
                    "The configured TradingView token has expired and no session cookies are available to "
                    + "mint a new one. Run tools/Update-TradingViewSession.ps1.");

            return configured;
        }

        var token = await FetchTokenAsync(cookieHeader, ct);
        Store(token);

        _logger.LogInformation("Refreshed the TradingView auth token, valid until {Expires:u}", _expiresUtc);
        return token;
    }

    private async Task<string> FetchTokenAsync(string cookieHeader, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ChartUrl);
        request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
        request.Headers.TryAddWithoutValidation("Referer", "https://www.tradingview.com/");
        request.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");

        using var httpClient = _httpClientFactory.CreateClient(HttpClientName);
        using var response = await httpClient.SendAsync(request, ct);

        if (!response.IsSuccessStatusCode)
            throw new TradingViewException(
                $"Could not load the TradingView chart page to mint a token (HTTP {(int)response.StatusCode}).");

        var html = await response.Content.ReadAsStringAsync(ct);
        var match = TokenRegex.Match(html);

        if (!match.Success)
            throw new TradingViewException(
                "The TradingView chart page carried no auth token - the session cookies have most likely "
                + "expired. Run tools/Update-TradingViewSession.ps1 to record a new session.");

        return match.Groups["token"].Value;
    }

    /// <summary>
    /// Caches a token and reads its lifetime out of the JWT payload. A token that cannot be read is treated
    /// as short lived rather than trusted indefinitely.
    /// </summary>
    private void Store(string token)
    {
        _token = token;
        _expiresUtc = ReadExpiry(token) ?? DateTime.UtcNow.AddMinutes(30);
    }

    private static DateTime? ReadExpiry(string token)
    {
        var parts = token.Split('.');
        if (parts.Length < 2)
            return null;

        try
        {
            var payload = Convert.FromBase64String(PadBase64Url(parts[1]));
            using var document = JsonDocument.Parse(payload);

            return document.RootElement.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var seconds)
                ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime
                : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    /// <summary>JWT payloads are base64url without padding; Convert.FromBase64String wants both fixed.</summary>
    private static string PadBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        return padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
    }
}
