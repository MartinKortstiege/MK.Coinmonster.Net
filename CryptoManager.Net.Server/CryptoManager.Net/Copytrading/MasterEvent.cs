using CryptoExchange.Net.SharedApis;

namespace CryptoManager.Net.Copytrading
{
    public enum MasterEventType
    {
        EntryFilled,
        ExitFilled,
        TpSet,
        TpMoved,
        TpCancelled,
        SlSet,
        SlMoved,
        SlCancelled,
        /// <summary>A new, still-open (not yet filled) non-reduceOnly futures Limit entry order — see MasterOrderClassifier.ClassifyFuturesOrder.</summary>
        EntryOrderPlaced,
        /// <summary>A previously-tracked open entry order's price and/or quantity changed.</summary>
        EntryOrderMoved,
        /// <summary>A previously-tracked open entry order was cancelled before it filled.</summary>
        EntryOrderCancelled
    }

    public record MasterEvent
    {
        public int GroupId { get; init; }
        public int MasterAccountId { get; init; }
        public string Symbol { get; init; } = string.Empty;
        /// <summary>Parsed base/quote asset for Symbol — empty string if the source order/position didn't have a resolved SharedSymbol (rare, defensive fallback).</summary>
        public string BaseAsset { get; init; } = string.Empty;
        public string QuoteAsset { get; init; } = string.Empty;
        public MasterEventType Type { get; init; }
        public decimal Qty { get; init; }
        public decimal Price { get; init; }

        /// <summary>
        /// The Master's futures position side this event belongs to (Long or Short) — Buy/Sell alone is
        /// ambiguous (a Buy both opens a Long and closes a Short). Always Long for Spot (no short-selling
        /// concept there — see MasterOrderClassifier.ClassifySpotFill/ClassifySpotTriggerOrder). Drives which
        /// side CopyTradeExecutor places on the Child: Long opens via Buy/closes via Sell, Short opens via
        /// Sell/closes via Buy — see MasterOrderClassifier.ClassifyFuturesFill/ClassifyFuturesEntryOrder for
        /// how this is derived from the raw order/position.
        /// </summary>
        public SharedPositionSide PositionSide { get; init; } = SharedPositionSide.Long;

        /// <summary>
        /// The real exchange order id for order-sourced events (spot trigger orders and fills, futures
        /// order fills). For futures TP/SL events derived from diffing position snapshots there is no
        /// underlying order, so this is a synthetic "{Symbol}|{PositionSide}" key instead. For a futures
        /// ExitFilled derived the same way (position size dropped to zero — see
        /// MasterOrderClassifier.ClassifyPositionDiff), the key additionally folds in the position's
        /// UpdateTime so a later, genuinely new close of the same symbol/side doesn't collide with an
        /// earlier one in the ProcessedMasterEvents dedup table.
        /// </summary>
        public string ExchangeOrderId { get; init; } = string.Empty;

        public DateTime Timestamp { get; init; } = DateTime.UtcNow;

        /// <summary>
        /// The Master's current average position entry price (SharedPosition.AverageOpenPrice), populated
        /// only for TP/SL events derived from MasterOrderClassifier.ClassifyPositionDiff. Used to translate
        /// Price (an absolute trigger price on the Master) into a percentage-of-entry offset that
        /// CopyTradeExecutor.HandleTpSlEventAsync re-applies to the Child's own (possibly different, due to
        /// slippage) entry price — this replicates the Master's risk/reward ratio rather than copying a raw
        /// price that could be meaningless (or even invalid, e.g. below the current price) against a
        /// different entry. Null for every other event type.
        /// </summary>
        public decimal? MasterEntryPrice { get; init; }

        /// <summary>Serialized snapshot of the underlying SharedSpotOrder/SharedFuturesOrder/SharedPosition, for journal/debug.</summary>
        public string RawJson { get; init; } = string.Empty;
    }
}
