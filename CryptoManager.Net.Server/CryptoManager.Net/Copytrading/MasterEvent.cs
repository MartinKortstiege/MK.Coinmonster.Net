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
        SlCancelled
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
        /// The real exchange order id for order-sourced events (spot trigger orders and fills, futures
        /// order fills). For futures TP/SL events derived from diffing position snapshots there is no
        /// underlying order, so this is a synthetic "{Symbol}|{PositionSide}" key instead.
        /// </summary>
        public string ExchangeOrderId { get; init; } = string.Empty;

        public DateTime Timestamp { get; init; } = DateTime.UtcNow;

        /// <summary>Serialized snapshot of the underlying SharedSpotOrder/SharedFuturesOrder/SharedPosition, for journal/debug.</summary>
        public string RawJson { get; init; } = string.Empty;
    }
}
