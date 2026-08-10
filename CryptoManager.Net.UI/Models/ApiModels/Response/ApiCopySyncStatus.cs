namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiCopySyncStatus
    {
        public int GroupId { get; set; }
        public string GroupName { get; set; } = string.Empty;
        public int LinkId { get; set; }
        public string ChildAccountLabel { get; set; } = string.Empty;
    }
}
