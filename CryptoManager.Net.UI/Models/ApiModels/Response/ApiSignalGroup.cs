namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public enum SignalGroupStatus
    {
        Active,
        Paused
    }

    /// <summary>Hedge (default): Long/Short can be open on the same symbol at once, so a Close needs an
    /// explicit side to be unambiguous. OneWay: this group's source only ever holds one position per symbol,
    /// so a Close that doesn't state Long/Short can still be matched by symbol alone.</summary>
    public enum SignalGroupPositionMode
    {
        Hedge,
        OneWay
    }

    public record ApiSignalGroup
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public SignalGroupStatus Status { get; set; }
        public SignalGroupPositionMode PositionMode { get; set; }
        public int SignalSourceId { get; set; }
        public string SignalSourceLabel { get; set; } = string.Empty;
        public string SignalSourceType { get; set; } = string.Empty;
        public int ChildCount { get; set; }
        public bool HasLiveChild { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
