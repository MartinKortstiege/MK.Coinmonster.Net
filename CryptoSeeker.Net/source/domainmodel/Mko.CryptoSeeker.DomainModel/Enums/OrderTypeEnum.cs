namespace Mko.CryptoSeeker.DomainModel.Enums
{
    /// <summary>
    /// Specifies the type of an order in the cryptocurrency trading domain.
    /// This enumeration defines common order types used when placing trades.
    /// </summary>
    public enum OrderTypeEnum
    {
        /// <summary>
        /// Represents a limit order, which is an order to buy or sell an asset at a specific price or better.
        /// </summary>
        Limit,
        /// <summary>
        /// Represents a market order, which is an order to buy or sell an asset immediately at the best available current price.
        /// </summary>
        Market,
        /// <summary>
        /// Represents any other order type not explicitly defined by <see cref="Limit"/> or <see cref="Market"/>.
        /// </summary>
        Other
    }
}

