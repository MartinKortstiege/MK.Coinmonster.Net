namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class AddSignalGroupRequest
    {
        public int SignalSourceId { get; set; }
        public string Name { get; set; } = string.Empty;
    }
}
