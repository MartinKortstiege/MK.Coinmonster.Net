namespace Mko.CryptoSeeker.DomainModel.Enums
{
    /// <summary>
    /// Provides definitions for various types of price ranges or levels used in financial analysis,
    /// typically within the context of market data. This class acts as a container for the
    /// <see cref="RangeTypeEnum"/> enumeration.
    /// </summary>
    public class RangeType
    {
        /// <summary>
        /// Defines the distinct categories of price ranges or levels that can be identified
        /// or classified within financial markets.
        /// </summary>
        public enum RangeTypeEnum
        {
            /// <summary>
            /// Specifies that no particular range type has been identified or is applicable.
            /// This serves as a default or unclassified state.
            /// </summary>
            None,
            /// <summary>
            /// Represents a Support level, which is a price point where a downtrend is expected
            /// to pause or reverse due to a concentration of demand.
            /// </summary>
            Support,
            /// <summary>
            /// Represents a Resistance level, which is a price point where an uptrend is expected
            /// to pause or reverse due to a concentration of supply.
            /// </summary>
            Resistance
        }
    }
}
