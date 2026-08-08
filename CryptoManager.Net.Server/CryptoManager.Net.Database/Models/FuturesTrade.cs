using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>
    /// A closed Futures position for a plain (non-Copytrading) UserApiKey, synced on-demand from the
    /// exchange's own closed-PnL history (FuturesTradeSyncService) rather than tracked live from an event
    /// stream - unlike MasterTrade/CopyTrade, there's no Copytrading engine watching this account, so this
    /// table is populated by periodically catching up via a REST call instead. One row per distinct
    /// ExchangeOrderId, already fully closed (the exchange's closed-PnL endpoint never returns open
    /// positions) - no separate Status/partial-close handling needed, unlike MasterTrade/CopyTrade.
    /// </summary>
    [Index(nameof(UserApiKeyId), nameof(ExchangeOrderId), IsUnique = true)]
    public class FuturesTrade
    {
        public int Id { get; set; }

        public int UserApiKeyId { get; set; }
        public virtual UserApiKey UserApiKey { get; set; } = default!;

        public string ExchangeOrderId { get; set; } = string.Empty;
        public string Symbol { get; set; } = string.Empty;
        public string BaseAsset { get; set; } = string.Empty;
        public string QuoteAsset { get; set; } = string.Empty;

        /// <summary>Entry side - Buy=Long, Sell=Short, same convention as MasterTrade.Side.</summary>
        public SharedOrderSide Side { get; set; }

        [Precision(28, 8)]
        public decimal Qty { get; set; }
        [Precision(28, 8)]
        public decimal EntryPrice { get; set; }
        [Precision(28, 8)]
        public decimal ExitPrice { get; set; }

        [Precision(28, 8)]
        public decimal RealizedPnl { get; set; }
        [Precision(28, 8)]
        public decimal? OpenFee { get; set; }
        [Precision(28, 8)]
        public decimal? CloseFee { get; set; }

        /// <summary>Used to compute ROI% against margin (EntryPrice*Qty/Leverage) instead of full notional -
        /// see FuturesController's Pct calculations. Null (rows synced before this field existed, or an
        /// exchange branch that couldn't determine it) falls back to notional-only, matching this app's
        /// pre-fix behavior rather than showing no % at all.</summary>
        [Precision(9, 2)]
        public decimal? Leverage { get; set; }

        public DateTime OpenTime { get; set; }
        public DateTime CloseTime { get; set; }
    }
}
