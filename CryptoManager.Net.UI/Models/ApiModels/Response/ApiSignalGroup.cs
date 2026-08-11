namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public enum SignalGroupStatus
    {
        Active,
        Paused
    }

    public record ApiSignalGroup
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public SignalGroupStatus Status { get; set; }
        public int SignalSourceId { get; set; }
        public string SignalSourceLabel { get; set; } = string.Empty;
        public string SignalSourceType { get; set; } = string.Empty;
        public int ChildCount { get; set; }
        public bool HasLiveChild { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
