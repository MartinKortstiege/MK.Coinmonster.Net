using System;
using Mko.CryptoSeeker.DomainModel.Enums;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Represents an order within the trading system, containing details such as exchange, price, quantity, and status.
    /// </summary>
    public class Order: BaseCommonObject
    {
        /// <summary>
        /// Gets or sets the exchange where this order was placed.
        /// </summary>
        public ExchangeEnum Exchange { get; set; }
        /// <summary>
        /// Gets or sets the unique identifier for the order.
        /// </summary>
        public string Id { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the trading symbol (e.g., 'BTC/USDT') associated with the order.
        /// </summary>
        public string Symbol { get; set; } = string.Empty;
        /// <summary>
        /// Gets or sets the price at which the order was placed or executed.
        /// Nullable if not applicable or pending.
        /// </summary>
        public decimal? Price { get; set; }
        /// <summary>
        /// Gets or sets the total quantity of assets specified in the order.
        /// Nullable if not applicable or pending.
        /// </summary>
        public decimal? Quantity { get; set; }
        /// <summary>
        /// Gets or sets the quantity of the order that has been successfully filled.
        /// Nullable if not applicable or pending.
        /// </summary>
        public decimal? QuantityFilled { get; set; }
        /// <summary>
        /// Gets or sets the current status of the order (e.g., New, PartiallyFilled, Filled, Canceled).
        /// </summary>
        public OrderStatusEnum Status { get; set; }
        /// <summary>
        /// Gets or sets the side of the order, indicating whether it's a buy or sell order.
        /// </summary>
        public OrderSideEnum Side { get; set; }
        /// <summary>
        /// Gets or sets the type of the order (e.g., Limit, Market, StopLimit).
        /// </summary>
        public OrderTypeEnum Type { get; set; }
        /// <summary>
        /// Gets or sets the timestamp when the order was created or last updated.
        /// </summary>
        public DateTime Timestamp { get; set; }
    }
}

