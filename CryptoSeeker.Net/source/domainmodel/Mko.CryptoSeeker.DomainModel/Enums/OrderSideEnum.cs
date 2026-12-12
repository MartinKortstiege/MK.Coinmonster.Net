namespace Mko.CryptoSeeker.DomainModel.Enums
{
    /// <summary>
    /// Specifies the side of an order, indicating whether it is a buy or a sell order.
    /// </summary>
    /// <remarks>
    /// This enumeration is used to clearly define the direction of a trading transaction.
    /// </remarks>
    public enum OrderSideEnum
    {
        /// <summary>
        /// Represents a buy order, where the intention is to purchase an asset.
        /// </summary>
        Buy = 1,
        /// <summary>
        /// Represents a sell order, where the intention is to dispose of an asset.
        /// </summary>
        Sell = 2,
    }
}

