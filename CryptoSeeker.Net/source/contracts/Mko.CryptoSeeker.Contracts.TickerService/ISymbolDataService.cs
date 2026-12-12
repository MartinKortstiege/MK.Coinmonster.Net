
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using System.Numerics;

namespace Mko.CryptoSeeker.Contracts
{
    /// <summary>
    /// Defines the contract for a service that provides symbol price data, typically historical cryptocurrency candle data.
    /// This service allows consumers to retrieve financial instrument price movements aggregated into specific time intervals.
    /// </summary>
    public interface ISymbolDataService
    {
        /// <summary>
        /// Asynchronously retrieves historical price data (candles) for a specified symbol from the earliest available date
        /// up to the latest available date.
        /// </summary>
        /// <param name="symbol">The trading pair symbol (e.g., "BTCUSD") for which to retrieve price data.</param>
        /// <param name="timeSpan">The time interval (e.g., 1 hour, 1 day) for each candle. This defines the aggregation period.</param>
        /// <returns>
        /// A task that represents the asynchronous operation. The task result contains an enumerable collection of <see cref="Candle"/> objects,
        /// ordered chronologically, representing the historical price data.
        /// </returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="symbol"/> is null or empty.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="timeSpan"/> is not a valid positive duration (e.g., TimeSpan.Zero or negative).</exception>
        /// <exception cref="InvalidOperationException">Thrown if the service is unable to retrieve data from the underlying source (e.g., due to network issues or API limits).</exception>
        Task<IEnumerable<Candle>> GetSymbolPriceAsync(string symbol, TimeSpan timeSpan);
        /// <summary>
        /// Asynchronously retrieves historical price data (candles) for a specified symbol within a given date range.
        /// </summary>
        /// <param name="symbol">The trading pair symbol (e.g., "BTCUSD") for which to retrieve price data.</param>
        /// <param name="timeSpan">The time interval (e.g., 1 hour, 1 day) for each candle. This defines the aggregation period.</param>
        /// <param name="startDate">The optional start date and time for the data retrieval. If null, data will be retrieved from the earliest available date.</param>
        /// <param name="endDate">The optional end date and time for the data retrieval. If null, data will be retrieved up to the latest available date.</param>
        /// <returns>
        /// A task that represents the asynchronous operation. The task result contains an enumerable collection of <see cref="Candle"/> objects,
        /// ordered chronologically, representing the historical price data within the specified range.
        /// </returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="symbol"/> is null or empty.</exception>
        /// <exception cref="ArgumentOutOfRangeException">
        /// Thrown if <paramref name="timeSpan"/> is not a valid positive duration, or if <paramref name="startDate"/> is later than <paramref name="endDate"/>.
        /// </exception>
        /// <exception cref="InvalidOperationException">Thrown if the service is unable to retrieve data from the underlying source (e.g., due to network issues or API limits).</exception>
        /// <param name="exchange">The exchange the symbol should be resolved against when the underlying data source needs to be consulted. Defaults to Binance for source compatibility with call sites that don't yet track a symbol's exchange.</param>
        Task<IEnumerable<Candle>> GetSymbolPriceAsync(string symbol, TimeSpan timeSpan, DateTime? startDate, DateTime? endDate = null, ExchangeEnum exchange = ExchangeEnum.Binance);
    }
}
