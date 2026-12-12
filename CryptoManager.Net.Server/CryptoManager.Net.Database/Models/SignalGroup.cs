namespace CryptoManager.Net.Database.Models
{
    public enum SignalGroupStatus
    {
        Active,
        Paused
    }

    /// <summary>Governs how SignalCorrelator's Symbol/Side fallback (no RefSourceRef) resolves a Close/
    /// PartialClose/ModifyTpSl signal. Hedge = 0 (default, today's behavior): Long and Short can be open on
    /// the same symbol simultaneously, so a Side-less signal can never be unambiguously matched and stays
    /// NoMatch. OneWay: this group's source is trusted to only ever hold one position per symbol at a time,
    /// so a Side-less signal matches by Symbol alone (Side is inherited from whichever position is found) -
    /// needed for signal sources (e.g. some Telegram channels) whose Close messages never state Long/Short.</summary>
    public enum SignalGroupPositionMode
    {
        Hedge,
        OneWay
    }

    /// <summary>Signal-Trading equivalent of CopyGroup - one signal source drives 1-N SignalLinks, each its
    /// own Child account with its own sizing/risk config. Unlike CopyGroup there is no "Master account" here;
    /// the SignalSource itself is the signal-giver.</summary>
    public class SignalGroup
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public SignalGroupStatus Status { get; set; }
        public SignalGroupPositionMode PositionMode { get; set; }
        public DateTime CreatedAt { get; set; }

        public int UserId { get; set; }
        public virtual User User { get; set; } = default!;

        public int SignalSourceId { get; set; }
        public virtual SignalSource SignalSource { get; set; } = default!;

        public virtual List<SignalLink> Links { get; set; } = new List<SignalLink>();
    }
}
