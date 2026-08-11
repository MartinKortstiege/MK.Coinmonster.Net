namespace CryptoManager.Net.Database.Models
{
    public enum SignalGroupStatus
    {
        Active,
        Paused
    }

    /// <summary>Signal-Trading equivalent of CopyGroup - one signal source drives 1-N SignalLinks, each its
    /// own Child account with its own sizing/risk config. Unlike CopyGroup there is no "Master account" here;
    /// the SignalSource itself is the signal-giver.</summary>
    public class SignalGroup
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public SignalGroupStatus Status { get; set; }
        public DateTime CreatedAt { get; set; }

        public int UserId { get; set; }
        public virtual User User { get; set; } = default!;

        public int SignalSourceId { get; set; }
        public virtual SignalSource SignalSource { get; set; } = default!;

        public virtual List<SignalLink> Links { get; set; } = new List<SignalLink>();
    }
}
