using Xunit;
using Mko.CryptoSeeker.Services.TickerService;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Mko.CryptoSeeker.DomainModel;
using Mko.Cryptoseeker.Services.RepositoryService;
using Mko.CryptoSeeker.Test;

namespace Mko.CryptoSeeker.Services.TickerService.Tests
{
    public class WatchListServiceTests
    {
        [Fact()]
        public async void LoadWatchlistAsyncTest()
        {
            var s = new WatchListService(new RepositoryService(TestHelper.GetAppConfiguration()));
            var x = await s.LoadWatchlistAsync();
          
            var result = await s.SaveWatchlistAsync(x);
        }

        [Fact()]
        public async void SaveWatchlistAsyncTest()
        {
            var s = new WatchListService(new RepositoryService(TestHelper.GetAppConfiguration()));
            var x = await s.LoadWatchlistAsync();
            var result = await s.SaveWatchlistAsync(x);
        }
    }
}
