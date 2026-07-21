namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public enum CopyGroupStatus
    {
        Active,
        Paused
    }

    public record ApiCopyGroup
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public CopyGroupStatus Status { get; set; }
        public int MasterAccountId { get; set; }
        public string MasterAccountLabel { get; set; } = string.Empty;
        public int ChildCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
    }
}
