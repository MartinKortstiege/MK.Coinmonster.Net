using Mko.CryptoSeeker.Services.CryptoManagerClient.Auth;

namespace Mko.CryptoSeeker.Apps.MauiClient.Auth
{
    /// <summary>
    /// Persists the CryptoManager JWT in MAUI SecureStorage so a login survives an app restart. Never
    /// remembers the password itself - the Login page re-prompts instead of auto-relogging, so there is no
    /// GetCredentialsAsync fallback here (see SI-2 AC1: tokens in SecureStorage, never in config files).
    /// </summary>
    public class SecureStorageAuthStore : ICryptoManagerAuthStore
    {
        private const string JwtKey = "cryptomanager_jwt";

        public Task<string?> GetJwtAsync() => SecureStorage.Default.GetAsync(JwtKey);

        public Task SetJwtAsync(string? jwt)
        {
            if (string.IsNullOrEmpty(jwt))
            {
                SecureStorage.Default.Remove(JwtKey);
                return Task.CompletedTask;
            }

            return SecureStorage.Default.SetAsync(JwtKey, jwt);
        }

        public Task<(string Email, string Password)?> GetCredentialsAsync() => Task.FromResult<(string, string)?>(null);

        public bool SupportsRefreshCookie => true;
    }
}
