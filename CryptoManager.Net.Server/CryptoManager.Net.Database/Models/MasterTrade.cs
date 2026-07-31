using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>
    /// The Master's own trade lifecycle, tracked independent of any CopyLink/Child - mirrors CopyTrade's
    /// shape but group-level (a Master position exists regardless of whether anyone currently copies it).
    /// Populated by MasterTradeTracker from the same MasterEvent stream MasterTrackerService already
    /// classifies, hooked into CopyEngineService.ProcessEventAsync (see MasterTradeTracker's own doc
    /// comment) - one row per distinct ExchangeOrderId, no blending across multiple entry fills, same
    /// convention CopyTrade already uses.
    /// </summary>
    [Index(nameof(CopyGroupId), nameof(ExchangeOrderId), IsUnique = true)]
    public class MasterTrade
    {
        public int Id { get; set; }

        public int CopyGroupId { get; set; }
        public virtual CopyGroup CopyGroup { get; set; } = default!;

        public string ExchangeOrderId { get; set; } = string.Empty;
        public string Symbol { get; set; } = string.Empty;
        public string BaseAsset { get; set; } = string.Empty;
        public string QuoteAsset { get; set; } = string.Empty;

        /// <summary>Entry side - Buy=Long, Sell=Short, same convention as CopyTrade.Side.</summary>
        public SharedOrderSide Side { get; set; }
        public SharedPositionSide PositionSide { get; set; }

        [Precision(28, 8)]
        public decimal Qty { get; set; }
        [Precision(28, 8)]
        public decimal EntryPrice { get; set; }
        [Precision(28, 8)]
        public decimal? ExitPrice { get; set; }
        [Precision(28, 8)]
        public decimal? RealizedPnl { get; set; }

        /// <summary>When RealizedPnl was last updated (every close, partial or final) - see CopyTrade.
        /// LastRealizedAt's doc comment for why this is separate from ClosedAt.</summary>
        public DateTime? LastRealizedAt { get; set; }

        public MasterTradeStatus Status { get; set; }

        public DateTime CreatedAt { get; set; }
        public DateTime? ClosedAt { get; set; }
    }

    public enum MasterTradeStatus
    {
        Open,
        Closed
    }
}
