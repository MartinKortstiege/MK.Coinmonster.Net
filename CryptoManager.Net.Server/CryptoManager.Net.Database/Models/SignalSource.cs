namespace CryptoManager.Net.Database.Models
{
    public enum SignalSourceType
    {
        Manual,
        Telegram,
        TradingView
    }

    public enum SignalSourceStatus
    {
        Ok,
        Degraded,
        Error
    }

    /// <summary>A configured instance of an external signal source (Signal-Trading epic, ST-1) - the
    /// signal-trading equivalent of UserApiKey: user-owned, typed, tested/validated before use. Ingest and
    /// execution (reading the actual chat/webhook, placing trades) land in later stories - this entity only
    /// covers configuration and connection status.</summary>
    public class SignalSource
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public virtual User User { get; set; } = default!;

        public SignalSourceType SourceType { get; set; }
        public string Label { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
        public SignalSourceStatus Status { get; set; } = SignalSourceStatus.Ok;
        public string? LastError { get; set; }
        public DateTime? LastActivityAt { get; set; }

        /// <summary>JSON-serialized Dictionary&lt;string,string&gt; of type-specific config (field set
        /// declared per SourceType by ISignalSourceDescriptor.ConfigFields). Values for keys the descriptor
        /// marks IsSecret are encrypted at rest via SignalSourceConfigProtector before this is ever
        /// serialized - never stored or returned in plaintext.</summary>
        public string ConfigJson { get; set; } = "{}";

        public DateTime CreatedAt { get; set; }
    }
}
