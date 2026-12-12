using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using Mko.Cryptoseeker.Contracts;
using CryptoExchange.Net.CommonObjects;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;


namespace Mko.CryptoSeeker.Services.TickerService
{
    /// <summary>
    /// Provides services for managing user watch lists, including loading and saving watch list entries.
    /// This service acts as an intermediary between the UI or business logic and the underlying
    /// repository for persistence operations related to watch lists.
    /// </summary>
    public class WatchListService : IWatchListService
    {
        private IRepositoryService repositoryService;
        /// <summary>
        /// Initializes a new instance of the <see cref="WatchListService"/> class.
        /// </summary>
        /// <param name="repositoryService">The repository service used for data persistence operations.</param>
        public WatchListService(IRepositoryService repositoryService)
        {
            this.repositoryService = repositoryService;
        }
        /// <summary>
        /// Asynchronously loads the watch list entries for the current user.
        /// </summary>
        /// <returns>A task that represents the asynchronous operation. The task result contains
        /// an enumerable collection of <see cref="WatchListEntry"/> objects representing the loaded watch list.</returns>
        public async Task<IEnumerable<WatchListEntry>> LoadWatchlistAsync()
        {
            var rm = new RepostitoryMessage<IEnumerable<WatchListEntry>> { ActionType = ActionTypeEnum.Load, DataType = DataTypeEnum.WatchList, Params = new Dictionary<string, object> { { "Categorie", "WatchList" }} };
            return await repositoryService.Execute(rm);
        }

        /// <summary>
        /// Asynchronously saves a collection of watch list entries.
        /// </summary>
        /// <param name="watchlists">An enumerable collection of <see cref="WatchListEntry"/> objects to be saved.</param>
        /// <returns>A task that represents the asynchronous operation. The task result is a boolean
        /// indicating whether the save operation was successfully initiated.</returns>
        public async Task<bool> SaveWatchlistAsync(IEnumerable<WatchListEntry> watchlists)
        {
            var rm = new RepostitoryMessage<IEnumerable<WatchListEntry>> { ActionType = ActionTypeEnum.Save, DataType = DataTypeEnum.WatchList, Data = watchlists, Params = new Dictionary<string, object> { { "Categorie", "WatchList" } } };
            repositoryService.Execute(rm);
            return true;
        }

      
    }
}

