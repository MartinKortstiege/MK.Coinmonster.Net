namespace CryptoManager.Net.Models.Response
{
    public class ApiFuturePosition
    {
        public int ApiKeyId { get; set; }
        public string ApiKeyName { get; set; } = string.Empty;
        public string Exchange { get; set; } = string.Empty;
        public string PositionId { get; set; } = string.Empty;
        public string TradingMode { get; set; } = string.Empty;
        public string PositionSide { get; set; } = string.Empty;
        public string MarginMode { get; set; } = string.Empty;
        public decimal PositionSize { get; set; }
        public decimal? AverageOpenPrice { get; set; }
        public decimal? UnrealizedPnl { get; set; }
        public decimal? LiquidationPrice { get; set; }
        public decimal? Leverage { get; set; }
        public DateTime? UpdateTime { get; set; }
        /// <summary>Margin, not full notional - PositionSize * AverageOpenPrice / Leverage, same formula
        /// FuturesController.Margin() already uses for closed trades.</summary>
        public decimal? Cost { get; set; }
        /// <summary>Estimated round-trip-fee-adjusted breakeven price - same simple convention as
        /// PositionChartDialog.Breakeven (Copytrading), not a per-account real-fee calculation.</summary>
        public decimal? Breakeven { get; set; }
        public decimal? TpPrice { get; set; }
        public decimal? SlPrice { get; set; }
        /// <summary>Realized PnL accumulated so far on this still-open position (e.g. prior partial closes) -
        /// best effort, null when the exchange doesn't report it (see BalancesController.GetRealizedPnl).</summary>
        public decimal? RealizedPnl { get; set; }
        /// <summary>Remembered Trailing TP activation price, if any - our own DB record of what was last
        /// configured (FuturesTrailingTp.ActivationPrice). Bybit never echoes the active price back on read,
        /// so for a trailing stop set directly on the exchange (not through our own dialog) this stays null
        /// even though TrailingTpDistance below correctly shows it as live.</summary>
        public decimal? TrailingTpActivationPrice { get; set; }
        /// <summary>Trailing TP distance - an ABSOLUTE price distance, NOT a percentage (matches Bybit's own
        /// native trailingStop unit). Prefers whatever's actually live on the exchange right now (Bybit only)
        /// over our own remembered DB config, so a trailing stop set directly on the exchange still shows up
        /// here. Null means no trailing stop is currently active at all.</summary>
        public decimal? TrailingTpDistance { get; set; }
        /// <summary>Live market price, refreshed roughly every second by FuturesPositionsTable's own polling
        /// timer (GetPricesAsync) - always null on the initial GetPositionsAsync load, populated client-side
        /// only.</summary>
        public decimal? Price { get; set; }
    }
}
