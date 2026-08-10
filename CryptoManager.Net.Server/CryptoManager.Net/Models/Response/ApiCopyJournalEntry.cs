using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Models.Response
{
    public record ApiCopyJournalEntry
    {
        public int Id { get; set; }
        public int CopyGroupId { get; set; }
        public int? CopyTradeId { get; set; }
        public DateTime Timestamp { get; set; }
        public CopyJournalLevel Level { get; set; }
        public CopyJournalEventType EventType { get; set; }
        public string MessageJson { get; set; } = "{}";
    }
}
