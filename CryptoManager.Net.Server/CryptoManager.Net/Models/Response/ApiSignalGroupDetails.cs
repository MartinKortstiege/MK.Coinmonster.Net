using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Models.Response
{
    public record ApiSignalGroupDetails
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public SignalGroupStatus Status { get; set; }
        public SignalGroupPositionMode PositionMode { get; set; }
        public int SignalSourceId { get; set; }
        public string SignalSourceLabel { get; set; } = string.Empty;
        public string SignalSourceType { get; set; } = string.Empty;
        public bool HasLiveChild { get; set; }
        public DateTime CreatedAt { get; set; }
        public List<ApiSignalLink> Links { get; set; } = new();
    }
}
