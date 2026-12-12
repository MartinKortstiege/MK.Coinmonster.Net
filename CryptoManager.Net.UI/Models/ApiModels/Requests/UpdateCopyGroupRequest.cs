namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class UpdateCopyGroupRequest
    {
        public string Name { get; set; } = string.Empty;
        public int MasterAccountId { get; set; }
        public string? TelegramTopicId { get; set; }
    }
}
