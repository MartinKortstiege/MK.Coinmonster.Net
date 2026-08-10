using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>Simulated order record for one UserApiKey (Exchange="Simulator") - backs
    /// SimulatorChildTradingClient's Get/CancelOrderAsync family. Market orders are inserted already Filled
    /// (the Simulator has no network delay to simulate); Limit orders are inserted Open and never
    /// auto-transition to Filled in Phase 1 - nothing here simulates live price movement crossing a limit
    /// price.</summary>
    public class SimulatorOrder
    {
        public int Id { get; set; }

        public int UserApiKeyId { get; set; }
        public virtual UserApiKey UserApiKey { get; set; } = default!;

        public string OrderId { get; set; } = string.Empty;
        public string? ClientOrderId { get; set; }
        public string Symbol { get; set; } = string.Empty;
        public string BaseAsset { get; set; } = string.Empty;
        public string QuoteAsset { get; set; } = string.Empty;
        public SharedOrderSide Side { get; set; }
        public SharedPositionSide? PositionSide { get; set; }
        public SharedOrderType Type { get; set; }
        public SharedOrderStatus Status { get; set; }

        [Precision(28, 8)]
        public decimal Quantity { get; set; }
        [Precision(28, 8)]
        public decimal? Price { get; set; }
        [Precision(28, 8)]
        public decimal? AveragePrice { get; set; }

        public DateTime CreatedAt { get; set; }
    }
}
