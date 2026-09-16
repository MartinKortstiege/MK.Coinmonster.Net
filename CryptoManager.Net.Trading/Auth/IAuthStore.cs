namespace CryptoManager.Net.Trading.Auth;

/// <summary>
/// Ported concept from CryptoSeeker.Net's ICryptoManagerAuthStore/SecureStorageAuthStore (already
/// proven-working there for a MAUI client of this same server) - stores the JWT for the currently
/// logged-in CryptoManager user. The concrete implementation (SecureStorage-backed) lives in
/// CoinMonsterMaui.Net itself, not here, since SecureStorage is a MAUI-only API and this library stays
/// platform-agnostic - same split as CryptoSeeker.Net's own ICryptoManagerAuthStore (here) vs.
/// SecureStorageAuthStore (in its MauiClient app project).
/// </summary>
public interface IAuthStore
{
    Task<string?> GetJwtAsync();
    Task SetJwtAsync(string? jwt);

    /// <summary>Never returns a remembered password in this app (no "remember me" - the Login page
    /// re-prompts instead of auto-relogging) - always null here, kept only so JwtAuthDelegatingHandler's
    /// refresh fallback compiles against the same shape CryptoSeeker.Net's handler already uses.</summary>
    Task<(string Email, string Password)?> GetCredentialsAsync();

    /// <summary>True on MAUI: the platform's HttpClient persists the refresh-token cookie across calls for
    /// the app's lifetime, so a 401 can be recovered via POST /users/refresh.</summary>
    bool SupportsRefreshCookie { get; }
}
