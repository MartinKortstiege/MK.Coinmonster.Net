namespace CryptoManager.Net.Database.Services
{
    public enum CopyRole
    {
        Master,
        Child
    }

    public record AccountRoleUsage(int AccountId, CopyRole Role, int GroupId, string GroupName);
}
