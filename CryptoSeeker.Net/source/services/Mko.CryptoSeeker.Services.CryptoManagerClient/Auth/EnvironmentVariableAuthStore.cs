namespace Mko.CryptoSeeker.Services.CryptoManagerClient.Auth
{
    /// <summary>
    /// Auth store for non-interactive processes (Console, live tests via TestHelper): reads
    /// CRYPTOMANAGER_EMAIL/CRYPTOMANAGER_PASSWORD once and keeps the JWT in memory for the process's
    /// lifetime (SI-2 AC3). There is no refresh cookie to persist across a short-lived batch process, so a
    /// 401 always falls back to a fresh login via GetCredentialsAsync.
    /// </summary>
    public class EnvironmentVariableAuthStore : ICryptoManagerAuthStore
    {
        private string? _jwt;

        public Task<string?> GetJwtAsync() => Task.FromResult(_jwt);

        public Task SetJwtAsync(string? jwt)
        {
            _jwt = jwt;
            return Task.CompletedTask;
        }

        public Task<(string Email, string Password)?> GetCredentialsAsync()
        {
            var email = Environment.GetEnvironmentVariable("CRYPTOMANAGER_EMAIL");
            var password = Environment.GetEnvironmentVariable("CRYPTOMANAGER_PASSWORD");
            if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
                return Task.FromResult<(string, string)?>(null);

            return Task.FromResult<(string, string)?>((email, password));
        }

        public bool SupportsRefreshCookie => false;
    }
}
