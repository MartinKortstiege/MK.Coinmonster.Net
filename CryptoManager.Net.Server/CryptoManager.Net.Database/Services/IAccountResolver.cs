using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Database.Services
{
    public interface IAccountResolver
    {
        Task<UserApiKey?> ResolveAsync(int userId, int accountId, CancellationToken ct = default);
        Task<UserApiKey?> ResolveDefaultAsync(int userId, string exchange, CancellationToken ct = default);
        Task<Dictionary<int, string>> GetLabelsAsync(int userId, IEnumerable<int> accountIds, CancellationToken ct = default);
        Task<Dictionary<int, decimal?>> GetForeignFeePctsAsync(int userId, IEnumerable<int> accountIds, CancellationToken ct = default);
        Task<IReadOnlyList<AccountRoleUsage>> GetRoleUsagesAsync(int userId, CancellationToken ct = default);
        Task<string?> FindBlockingCopyGroupNameAsync(int userId, int accountId, CancellationToken ct = default);

        /// <summary>Signal-Trading equivalent, checked separately from FindBlockingCopyGroupNameAsync since a
        /// UserApiKey can be blocked from deletion by either subsystem independently (ApiKeysController checks
        /// both). Not folded into GetRoleUsagesAsync/AccountRoleUsage - SignalLink.ChildApiKeyId isn't the
        /// same kind of "account role" Copytrading's Master/Child usage tracks.</summary>
        Task<string?> FindBlockingSignalGroupNameForChildAsync(int userId, int childApiKeyId, CancellationToken ct = default);
    }
}
