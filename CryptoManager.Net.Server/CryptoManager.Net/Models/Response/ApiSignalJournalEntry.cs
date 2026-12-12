using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Models.Response
{
    public record ApiSignalJournalEntry
    {
        public int Id { get; set; }
        public int? SignalSourceId { get; set; }
        public int? SignalGroupId { get; set; }
        public DateTime Timestamp { get; set; }
        public SignalJournalLevel Level { get; set; }
        public SignalJournalEventType EventType { get; set; }
        public string MessageJson { get; set; } = "{}";
    }
}
