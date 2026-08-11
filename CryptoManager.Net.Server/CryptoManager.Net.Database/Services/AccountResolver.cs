using CryptoManager.Net.Database.Models;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Services
{
    public class AccountResolver : IAccountResolver
    {
        private readonly TrackerContext _dbContext;

        public AccountResolver(TrackerContext dbContext)
        {
            _dbContext = dbContext;
        }

        public async Task<UserApiKey?> ResolveAsync(int userId, int accountId, CancellationToken ct = default)
        {
            return await _dbContext.UserApiKeys.Where(x => x.UserId == userId && x.Id == accountId).SingleOrDefaultAsync(ct);
        }

        public async Task<UserApiKey?> ResolveDefaultAsync(int userId, string exchange, CancellationToken ct = default)
        {
            return await _dbContext.UserApiKeys.Where(x => x.UserId == userId && x.Exchange == exchange && x.IsDefault).SingleOrDefaultAsync(ct);
        }

        public async Task<Dictionary<int, string>> GetLabelsAsync(int userId, IEnumerable<int> accountIds, CancellationToken ct = default)
        {
            var ids = accountIds.Distinct().ToList();
            var keys = await _dbContext.UserApiKeys
                .Where(x => x.UserId == userId && ids.Contains(x.Id))
                .AsNoTracking()
                .ToListAsync(ct);

            return keys.ToDictionary(x => x.Id, x => $"{x.Exchange} - {x.Name}");
        }

        public async Task<Dictionary<int, decimal?>> GetForeignFeePctsAsync(int userId, IEnumerable<int> accountIds, CancellationToken ct = default)
        {
            var ids = accountIds.Distinct().ToList();
            var keys = await _dbContext.UserApiKeys
                .Where(x => x.UserId == userId && ids.Contains(x.Id))
                .Select(x => new { x.Id, x.ForeignFeePct })
                .AsNoTracking()
                .ToListAsync(ct);

            return keys.ToDictionary(x => x.Id, x => x.ForeignFeePct);
        }

        public async Task<IReadOnlyList<AccountRoleUsage>> GetRoleUsagesAsync(int userId, CancellationToken ct = default)
        {
            var masterUsages = await _dbContext.CopyGroups
                .Where(x => x.UserId == userId)
                .AsNoTracking()
                .Select(x => new AccountRoleUsage(x.MasterAccountId, CopyRole.Master, x.Id, x.Name))
                .ToListAsync(ct);

            var childUsages = await _dbContext.CopyLinks
                .Where(x => x.CopyGroup.UserId == userId)
                .AsNoTracking()
                .Select(x => new AccountRoleUsage(x.ChildAccountId, CopyRole.Child, x.CopyGroupId, x.CopyGroup.Name))
                .ToListAsync(ct);

            masterUsages.AddRange(childUsages);
            return masterUsages;
        }

        public async Task<string?> FindBlockingCopyGroupNameAsync(int userId, int accountId, CancellationToken ct = default)
        {
            var usages = await GetRoleUsagesAsync(userId, ct);
            return usages.FirstOrDefault(x => x.AccountId == accountId)?.GroupName;
        }

        public async Task<string?> FindBlockingSignalGroupNameForChildAsync(int userId, int childApiKeyId, CancellationToken ct = default)
        {
            return await _dbContext.SignalLinks
                .Where(x => x.SignalGroup.UserId == userId && x.ChildApiKeyId == childApiKeyId)
                .Select(x => x.SignalGroup.Name)
                .FirstOrDefaultAsync(ct);
        }
    }
}
