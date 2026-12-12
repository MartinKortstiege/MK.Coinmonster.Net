using Mko.CryptoSeeker.DomainModel;

namespace Mko.CryptoSeeker.Contracts
{
    /// <summary>
    /// Defines the contract for a client service responsible for retrieving cryptocurrency market data.
    /// </summary>
    /// <remarks>
    /// This interface provides methods to access various types of market information,
    /// such as coin data for watch lists, from an external data source.
    /// Implementations of this interface should handle data fetching and parsing.
    /// </remarks>
    public interface IMarketDataClient
    {
        /// <summary>
        /// Asynchronously retrieves a specified number of top cryptocurrency coins suitable for a watch list.
        /// </summary>
        /// <param name="topCount">The maximum number of top-ranked coins to retrieve.
        /// Typically, "top" refers to coins ranked by market capitalization.</param>
        /// <returns>
        /// A <see cref="Task{TResult}"/> that represents the asynchronous operation.
        /// The task result is an <see cref="IEnumerable{T}"/> of <see cref="WatchListEntry"/> objects,
        /// each containing consolidated data for a cryptocurrency coin.
        /// Returns an empty collection if no data is found or if the request cannot be fulfilled.
        /// </returns>
        /// <exception cref="System.OperationCanceledException">
        /// The operation was canceled. This exception is typically thrown if a CancellationToken (not explicitly shown here but common in async methods) was used and cancellation was requested.
        /// </exception>
        /// <exception cref="System.Net.Http.HttpRequestException">
        /// An error occurred during the HTTP request, indicating network issues or problems with the remote API.
        /// </exception>
        /// <exception cref="System.Exception">
        /// A general exception occurred during the data retrieval process, such as data parsing errors or unexpected API responses.
        /// </exception>
        Task<IEnumerable<WatchListEntry>> GetCoinsData(int topCount);
    }
}
