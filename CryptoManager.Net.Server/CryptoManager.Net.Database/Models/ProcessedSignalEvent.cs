using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>Persisted dedup record for ingested Signals - mirrors ProcessedMasterEvent's role for
    /// MasterEvents. The idempotency gate (SignalIngestGate) checks this BEFORE publishing to the Signal
    /// channel, so a source redelivering the same message (reconnect/catch-up poll, webhook retry) after a
    /// restart never produces a second Signal.</summary>
    [Index(nameof(SignalSourceId), nameof(SourceRef), IsUnique = true)]
    public class ProcessedSignalEvent
    {
        public int Id { get; set; }

        public int SignalSourceId { get; set; }
        public virtual SignalSource SignalSource { get; set; } = default!;

        public string SourceRef { get; set; } = string.Empty;
        public DateTime ProcessedAt { get; set; }
    }
}
