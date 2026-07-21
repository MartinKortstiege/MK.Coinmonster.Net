namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class AddCopyGroupRequest
    {
        public string Name { get; set; } = string.Empty;
        public int MasterAccountId { get; set; }
    }
}
