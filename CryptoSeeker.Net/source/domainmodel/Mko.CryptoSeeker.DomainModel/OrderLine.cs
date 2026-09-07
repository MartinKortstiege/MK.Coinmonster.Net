namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Represents a single line item within an order, typically used in a cryptocurrency trading
    /// or financial application to detail a specific trade or position.
    /// </summary>
    public class OrderLine
    {
        /// <summary>
        /// Gets or sets the sequential index or unique identifier for this order line
        /// within a collection of order lines.
        /// </summary>
        public int Index { get; set; }
        /// <summary>
        /// Gets or sets the price at which the asset for this order line was bought or sold.
        /// </summary>
        public double Price { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the 'buy' action for this order line
        /// has been successfully executed.
        /// </summary>
        public bool BuyIsExecuted { get; set; }

        /// <summary>
        /// Gets or sets the quantity or volume of the asset involved in this order line.
        /// </summary>
        public double Amount { get; set; }
    }
}
