namespace Mko.CryptoSeeker.Services.CryptoManagerClient.Auth
{
    /// <summary>
    /// Stores the JWT for the currently logged-in CryptoManager user and, where the platform allows
    /// remembering a password (Console via environment variables), the credentials needed to re-login
    /// when no refresh cookie is available.
    /// </summary>
    public interface ICryptoManagerAuthStore
    {
        Task<string?> GetJwtAsync();
        Task SetJwtAsync(string? jwt);
        Task<(string Email, string Password)?> GetCredentialsAsync();

        /// <summary>True when the platform's HttpClient persists the refresh-token cookie across calls for
        /// the app's lifetime (MAUI), so a 401 can be recovered via POST /users/refresh. False when it can't
        /// (Console, one process per run) - a 401 there falls back to a fresh login via GetCredentialsAsync.</summary>
        bool SupportsRefreshCookie { get; }
    }
}
