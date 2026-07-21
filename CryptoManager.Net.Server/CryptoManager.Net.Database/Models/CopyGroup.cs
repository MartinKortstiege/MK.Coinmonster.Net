namespace CryptoManager.Net.Database.Models
{
    public class CopyGroup
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public CopyGroupStatus Status { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }

        public int UserId { get; set; }
        public virtual User User { get; set; } = default!;

        public int MasterAccountId { get; set; }
        public virtual UserApiKey MasterAccount { get; set; } = default!;

        public virtual List<CopyLink> Links { get; set; } = new List<CopyLink>();
    }

    public enum CopyGroupStatus
    {
        Active,
        Paused
    }
}
