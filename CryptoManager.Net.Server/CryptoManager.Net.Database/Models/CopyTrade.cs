using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    [Index(nameof(CopyLinkId), nameof(MasterOrderId), IsUnique = true)]
    public class CopyTrade
    {
        public int Id { get; set; }

        public int CopyLinkId { get; set; }
        public virtual CopyLink CopyLink { get; set; } = default!;

        public string MasterOrderId { get; set; } = string.Empty;
        public string MasterTradeIds { get; set; } = "[]";
        public string Symbol { get; set; } = string.Empty;
        public SharedOrderSide Side { get; set; }

        [Precision(28, 8)]
        public decimal MasterQty { get; set; }
        [Precision(28, 8)]
        public decimal MasterEntryPrice { get; set; }

        [Precision(28, 8)]
        public decimal ChildQty { get; set; }
        [Precision(28, 8)]
        public decimal? ChildEntryPrice { get; set; }
        public string? ChildEntryOrderId { get; set; }
        public string? ChildTpOrderId { get; set; }
        public string? ChildSlOrderId { get; set; }

        [Precision(28, 8)]
        public decimal? TpPrice { get; set; }
        [Precision(28, 8)]
        public decimal? SlPrice { get; set; }
        [Precision(28, 8)]
        public decimal? TrailingHighWatermark { get; set; }

        public CopyTradeSlMode SlMode { get; set; }
        public CopyTradeStatus Status { get; set; }

        public string? RejectReasonCode { get; set; }
        public string? RejectDetailJson { get; set; }

        public DateTime CreatedAt { get; set; }
        public DateTime? ClosedAt { get; set; }

        public virtual List<CopyJournalEntry> JournalEntries { get; set; } = new List<CopyJournalEntry>();
    }

    public enum CopyTradeSlMode
    {
        Native,
        EngineManaged
    }

    public enum CopyTradeStatus
    {
        Pending,
        Copied,
        Rejected,
        AwaitingApproval,
        Closed,
        Error
    }
}
