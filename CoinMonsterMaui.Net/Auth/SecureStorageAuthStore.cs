using CryptoManager.Net.Trading.Auth;

namespace CoinMonsterMaui.Net.Auth
{
    /// <summary>
    /// Ported from CryptoSeeker.Net's own SecureStorageAuthStore (Mko.CryptoSeeker.Apps.MauiClient.Auth) -
    /// already proven working there for a MAUI client of this same server. Persists the CryptoManager JWT in
    /// MAUI SecureStorage so a login survives an app restart. Never remembers the password itself - the
    /// Login page re-prompts instead of auto-relogging, so there is no GetCredentialsAsync fallback here.
    /// </summary>
    public class SecureStorageAuthStore : IAuthStore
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
