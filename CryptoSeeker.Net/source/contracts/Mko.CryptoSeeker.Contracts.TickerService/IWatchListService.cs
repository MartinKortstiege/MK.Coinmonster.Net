using Mko.CryptoSeeker.DomainModel;

namespace Mko.CryptoSeeker.Contracts
{
    /// <summary>
    /// Defines the contract for a service that manages user watchlists.
    /// This service provides functionality to load and save collections of watchlist entries,
    /// typically used for monitoring specific cryptocurrencies or assets.
    /// </summary>
    public interface IWatchListService
    {
        /// <summary>
        /// Asynchronously loads the current user's watchlist entries.
        /// </summary>
        /// <returns>
        /// A <see cref="Task{TResult}"/> that represents the asynchronous operation.
        /// The task result contains an <see cref="IEnumerable{T}"/> of <see cref="WatchListEntry"/> objects,
        /// representing the loaded watchlist. Returns an empty collection if no watchlist is found or available.
        /// </returns>
        Task<IEnumerable<WatchListEntry>> LoadWatchlistAsync();
        /// <summary>
        /// Asynchronously saves a collection of watchlist entries for the current user.
        /// This operation typically replaces the existing watchlist with the provided collection.
        /// </summary>
        /// <param name="watchLists">
        /// An <see cref="IEnumerable{T}"/> of <see cref="WatchListEntry"/> objects representing the watchlist to be saved.
        /// This collection should contain all entries that are to be present in the watchlist after the operation.
        /// </param>
        /// <returns>
        /// A <see cref="Task{TResult}"/> that represents the asynchronous operation.
        /// The task result is <c>true</c> if the watchlist was successfully saved; otherwise, <c>false</c>.
        /// </returns>
        Task<bool> SaveWatchlistAsync(IEnumerable<WatchListEntry> watchLists);
    }
}
