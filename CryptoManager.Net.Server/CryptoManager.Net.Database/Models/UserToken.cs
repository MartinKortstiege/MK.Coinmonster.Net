namespace CryptoManager.Net.Database.Models
{
    public class UserToken
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public string Token { get; set; } = string.Empty;
        public UserTokenType Type { get; set; }
        public DateTime ExpireTime { get; set; }
        public DateTime? UsedTime { get; set; }
    }

    public enum UserTokenType
    {
        EmailConfirmation,
        PasswordReset
    }
}
