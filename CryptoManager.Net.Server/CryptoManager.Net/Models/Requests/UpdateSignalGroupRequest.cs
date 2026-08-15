using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Models.Requests
{
    public class UpdateSignalGroupRequest
    {
        public string Name { get; set; } = string.Empty;
        public SignalGroupPositionMode PositionMode { get; set; }
    }
}
