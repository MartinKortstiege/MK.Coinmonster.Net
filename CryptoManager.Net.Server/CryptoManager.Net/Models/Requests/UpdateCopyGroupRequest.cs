namespace CryptoManager.Net.Models.Requests
{
    public class UpdateCopyGroupRequest
    {
        public string Name { get; set; } = string.Empty;
        public int MasterAccountId { get; set; }
        public string? TelegramTopicId { get; set; }
    }
}
