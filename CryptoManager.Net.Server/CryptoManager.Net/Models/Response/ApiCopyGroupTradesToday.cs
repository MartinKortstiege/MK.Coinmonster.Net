namespace CryptoManager.Net.Models.Response
{
    /// <summary>Trade counts for the current UTC day, split by opened Long/Short. Master counts come from
    /// CopyJournalEntry rows (EventType.MasterEntryFilled) since Master fills aren't stored as their own
    /// rows; Child counts come directly from CopyTrade.CreatedAt/Side across the group's links.</summary>
    public record ApiCopyGroupTradesToday
    {
        public int GroupId { get; set; }
        public int MasterTotal { get; set; }
        public int MasterLong { get; set; }
        public int MasterShort { get; set; }
        public int ChildTotal { get; set; }
        public int ChildLong { get; set; }
        public int ChildShort { get; set; }
    }
}
