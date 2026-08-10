using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>
    /// Persisted dedup record for classified MasterEvents. In-process dedup already happens inside the
    /// CryptoExchange.Net trackers, but that state doesn't survive a MasterTrackerService restart — after
    /// restart, the tracker's catch-up poll re-delivers recent order/position data, which would otherwise
    /// re-emit already-journaled events. ExchangeEventId is built by MasterOrderClassifier.BuildDedupKey.
    /// </summary>
    [Index(nameof(CopyGroupId), nameof(ExchangeEventId), IsUnique = true)]
    public class ProcessedMasterEvent
    {
        public int Id { get; set; }

        public int CopyGroupId { get; set; }
        public virtual CopyGroup CopyGroup { get; set; } = default!;

        public string ExchangeEventId { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
    }
}
