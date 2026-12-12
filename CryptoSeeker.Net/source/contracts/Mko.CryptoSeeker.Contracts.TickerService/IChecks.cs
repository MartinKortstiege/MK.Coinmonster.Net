using Mko.CryptoSeeker.DomainModel;

namespace Mko.Cryptoseeker.Contracts
{
    /// <summary>
    /// Defines a contract for objects that perform a series of checks or analyses
    /// on financial market data, typically represented by candlestick information.
    /// Implementations of this interface are responsible for loading the necessary
    /// data and then executing the defined calculations.
    /// </summary>
    public interface IChecks
    {
        /// <summary>
        /// Executes the defined checks or analyses based on the currently loaded data.
        /// </summary>
        /// <remarks>
        /// This method processes the data previously loaded via the <see cref="Load(Candle[])"/> method
        /// and compiles the results into an array of <see cref="CheckResultEntries"/>.
        /// </remarks>
        /// <returns>
        /// An array of <see cref="CheckResultEntries"/>, each representing a specific result
        /// or outcome from the performed checks. Returns an empty array if no data has been loaded
        /// or if no checks yielded results.
        /// </returns>
        CheckResultEntries[] Calculate();
        /// <summary>
        /// Loads the financial market data into the object for subsequent analysis or checking.
        /// </summary>
        /// <remarks>
        /// This method prepares the object with the necessary input data. It is typically called
        /// before invoking the <see cref="Calculate"/> method. Subsequent calls to this method
        /// may overwrite previously loaded data.
        /// </remarks>
        /// <param name="data">
        /// An array of <see cref="Candle"/> objects representing historical financial market data,
        /// such as open, high, low, and close prices for specific time intervals.
        /// </param>
        void Load(Candle[] data);
    }
}
