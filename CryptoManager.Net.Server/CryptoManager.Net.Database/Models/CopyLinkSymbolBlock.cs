using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>
    /// Per-(link, symbol, side) equivalent of CopyLink.CopyingStopped - "stop copying just this coin" from the
    /// positions dashboard, rather than the whole child. A row's mere existence blocks new/enlarging entries
    /// for that exact (CopyLinkId, Symbol, PositionSide) in CopyTradeExecutor.HandleEntryFilledAsync, same as
    /// CopyingStopped does link-wide - exits and TP/SL are untouched, so an already-open position still winds
    /// down naturally via the Master's own future exits. Deleting the row (not a bool flag) resumes copying -
    /// simpler than a soft-disable column since a block is a rare, deliberate, all-or-nothing per-position
    /// state with no history worth keeping once lifted.
    /// </summary>
    [Index(nameof(CopyLinkId), nameof(Symbol), nameof(PositionSide), IsUnique = true)]
    public class CopyLinkSymbolBlock
    {
        public int Id { get; set; }

        public int CopyLinkId { get; set; }
        public virtual CopyLink CopyLink { get; set; } = default!;

        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }

        public DateTime CreatedAt { get; set; }
    }
}
