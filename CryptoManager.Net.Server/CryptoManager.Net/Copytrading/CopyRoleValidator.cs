using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Models.Response;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Enforces the Copytrading role rules: an account may only ever be Master XOR Child
    /// across all of a user's groups, and a Child belongs to at most one group.
    /// Pure and DB-free so it can be unit tested against a fabricated usage list.
    /// </summary>
    public static class CopyRoleValidator
    {
        public static ApiError? ValidateMaster(int accountId, int? currentGroupId, IReadOnlyCollection<AccountRoleUsage> existingUsages)
        {
            var childUsage = existingUsages.FirstOrDefault(x => x.AccountId == accountId && x.Role == CopyRole.Child);
            if (childUsage != null)
                return ApiErrors.AccountAlreadyChild(childUsage.GroupName);

            var otherMasterUsage = existingUsages.FirstOrDefault(x => x.AccountId == accountId && x.Role == CopyRole.Master && x.GroupId != currentGroupId);
            if (otherMasterUsage != null)
                return ApiErrors.AccountAlreadyMaster(otherMasterUsage.GroupName);

            return null;
        }

        public static ApiError? ValidateChild(int accountId, int groupId, int masterAccountId, IReadOnlyCollection<AccountRoleUsage> existingUsages)
        {
            if (accountId == masterAccountId)
                return ApiErrors.MasterCannotBeChildOfOwnGroup;

            var masterUsage = existingUsages.FirstOrDefault(x => x.AccountId == accountId && x.Role == CopyRole.Master);
            if (masterUsage != null)
                return ApiErrors.AccountAlreadyMaster(masterUsage.GroupName);

            var otherChildUsage = existingUsages.FirstOrDefault(x => x.AccountId == accountId && x.Role == CopyRole.Child && x.GroupId != groupId);
            if (otherChildUsage != null)
                return ApiErrors.AccountAlreadyChild(otherChildUsage.GroupName);

            return null;
        }
    }
}
