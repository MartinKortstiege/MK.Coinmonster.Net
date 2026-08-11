using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;

namespace CryptoManager.Net.Server.Tests.TestUtilities
{
    /// <summary>Minimal stand-in for tests that don't exercise account resolution (e.g. pause/resume).</summary>
    public class FakeAccountResolver : IAccountResolver
    {
        public Task<UserApiKey?> ResolveAsync(int userId, int accountId, CancellationToken ct = default) => Task.FromResult<UserApiKey?>(null);
        public Task<UserApiKey?> ResolveDefaultAsync(int userId, string exchange, CancellationToken ct = default) => Task.FromResult<UserApiKey?>(null);
        public Task<Dictionary<int, string>> GetLabelsAsync(int userId, IEnumerable<int> accountIds, CancellationToken ct = default) => Task.FromResult(new Dictionary<int, string>());
        public Task<Dictionary<int, decimal?>> GetForeignFeePctsAsync(int userId, IEnumerable<int> accountIds, CancellationToken ct = default) => Task.FromResult(new Dictionary<int, decimal?>());
        public Task<IReadOnlyList<AccountRoleUsage>> GetRoleUsagesAsync(int userId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AccountRoleUsage>>([]);
        public Task<string?> FindBlockingCopyGroupNameAsync(int userId, int accountId, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<string?> FindBlockingSignalGroupNameForChildAsync(int userId, int childApiKeyId, CancellationToken ct = default) => Task.FromResult<string?>(null);
    }
}
