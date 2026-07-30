using Bybit.Net.Enums;

namespace CryptoManager.Net.Copytrading.MasterSimulator
{
    public enum SimSide
    {
        Long,
        Short
    }

    /// <summary>One Master-side position this run opened - tracked purely in this process's memory (not read back from the exchange as the source of truth) so every subsequent action on it can log the same TradeId, letting all CSV rows for one position be filtered together.</summary>
    public class SimulatedPosition
    {
        public required string TradeId { get; init; }
        public required string Symbol { get; init; }
        public required string BaseAsset { get; init; }
        public required SimSide Side { get; init; }
        public required PositionIdx PositionIdx { get; init; }
        public decimal Quantity { get; set; }
        public decimal EntryPrice { get; set; }
        public decimal? TpPrice { get; set; }
        public decimal? SlPrice { get; set; }
        public required decimal QuantityStep { get; init; }
        public required decimal MinOrderQuantity { get; init; }
    }
}
