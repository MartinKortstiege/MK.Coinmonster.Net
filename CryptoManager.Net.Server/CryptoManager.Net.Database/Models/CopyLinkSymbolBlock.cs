using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>
    /// Per-(link, symbol, side) equivalent of CopyLink.CopyingStopped - "stop copying just this coin" from the
    /// positions dashboard, rather than the whole child. A row's mere existence blocks new/enlarging entries
    /// (and mirrored pending entry orders) for that exact (CopyLinkId, Symbol, PositionSide) in
    /// CopyTradeExecutor, same as CopyingStopped does link-wide. Mode distinguishes how much else is still
    /// copied: SoftStop still mirrors Close/PartialClose (an already-open position winds down naturally) but
    /// no longer mirrors TP/SL changes; Paused mirrors nothing at all, not even closes. Deleting the row (not
    /// a bool flag) resumes copying - simpler than a soft-disable column since a block is a rare, deliberate
    /// per-position state with no history worth keeping once lifted.
    /// </summary>
    [Index(nameof(CopyLinkId), nameof(Symbol), nameof(PositionSide), IsUnique = true)]
    public class CopyLinkSymbolBlock
    {
        public int Id { get; set; }

        public int CopyLinkId { get; set; }
        public virtual CopyLink CopyLink { get; set; } = default!;

        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }

        public CopySymbolStopMode Mode { get; set; } = CopySymbolStopMode.SoftStop;

        public DateTime CreatedAt { get; set; }
    }

    /// <summary>SoftStop: no new/enlarging entries, no mirrored pending entry orders, no TP/SL sync - but an
    /// existing Child position still gets Close/PartialClose mirrored so it can wind down. Paused: nothing at
    /// all is mirrored for this position, not even closes.</summary>
    public enum CopySymbolStopMode
    {
        SoftStop,
        Paused
    }
}
