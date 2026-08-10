using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    public enum SimulatorPlanEventType
    {
        Entry,
        Exit
    }

    /// <summary>
    /// One historical Entry or Exit event within a SimulatorPlan, in replay order. No raw Side column -
    /// deliberately, so hand-editing the Ablaufplan CSV can't produce a "Side says Sell but PositionSide says
    /// Long" contradiction; Side is always derived from EventType+PositionSide at replay time, the same way
    /// MasterOrderClassifier already derives it (see SimulatorMasterEventSource).
    /// </summary>
    [Index(nameof(SimulatorPlanId), nameof(ExchangeOrderId), IsUnique = true)]
    public class SimulatorPlanEntry
    {
        public int Id { get; set; }

        public int SimulatorPlanId { get; set; }
        public virtual SimulatorPlan SimulatorPlan { get; set; } = default!;

        public int SequenceNumber { get; set; }
        public DateTime Timestamp { get; set; }
        public SimulatorPlanEventType EventType { get; set; }

        public string Symbol { get; set; } = string.Empty;
        public string BaseAsset { get; set; } = string.Empty;
        public string QuoteAsset { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }

        [Precision(28, 8)]
        public decimal Qty { get; set; }
        [Precision(28, 8)]
        public decimal Price { get; set; }

        /// <summary>The real historical order id this row was exported from - becomes MasterEvent.
        /// ExchangeOrderId, so must be unique within the plan (enforced by the index above).</summary>
        public string ExchangeOrderId { get; set; } = string.Empty;
    }
}
