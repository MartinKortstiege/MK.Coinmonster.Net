using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Models.Response
{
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

        /// <summary>True when any of this group's links point at a "live" UserApiKey - a signal source has no
        /// Environment concept of its own (unlike Copytrading's Master account), so unlike CopyGroup this
        /// can't be validated/prevented at Link-creation time, only surfaced as a UI warning (ST-3
        /// acceptance criteria).</summary>
        public bool HasLiveChild { get; set; }

        public DateTime CreatedAt { get; set; }
    }
}
