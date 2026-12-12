using CryptoManager.Net.UI.Models.ApiModels.Response;

namespace CryptoManager.Net.UI.Models.ApiModels.Requests
{
    public class AddSignalGroupRequest
    {
        public int SignalSourceId { get; set; }
        public string Name { get; set; } = string.Empty;
        public SignalGroupPositionMode PositionMode { get; set; }
    }
}
