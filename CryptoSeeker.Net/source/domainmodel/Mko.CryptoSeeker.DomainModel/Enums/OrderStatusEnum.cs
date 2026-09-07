namespace Mko.CryptoSeeker.DomainModel.Enums
{
    /// <summary>
    /// Represents the various states an order can be in throughout its lifecycle.
    /// </summary>
    public enum OrderStatusEnum
    {
        /// <summary>
        /// Indicates an order that has been placed and is currently active, meaning it is not yet fully filled or canceled.
        /// </summary>
        Active,
        /// <summary>
        /// Indicates an order that has been canceled by the user or the system.
        /// </summary>
        Canceled,
        /// <summary>
        /// Indicates an order that has been completely filled and is no longer active.
        /// </summary>
        Filled
    }
}

