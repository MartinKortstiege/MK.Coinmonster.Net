using Xunit;
using Mko.Cryptoseeker.Services.RepositoryService;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Contracts;

namespace Mko.Cryptoseeker.Services.RepositoryService.Tests
{
    public class RepositoryServiceTests
    {
        private readonly List<WatchListEntry> watchListEntries = new List<WatchListEntry> { new WatchListEntry { BotType = BotTypeEnum.SpotGrid, CreatedOn = DateTime.Now } };

        [Fact()]
        public async void SaveTest()
        {
            //var s = new RepositoryService();
            //var x = await s.SaveAsync<List<WatchListEntry>>(watchListEntries, "Test");
            //Assert.True(File.Exists(x));
            //if (File.Exists(x)) { File.Delete(x); }
        }

        [Fact()]
        public async void LoadTest()
        {
            //var fileName = "TestWatchlist";
            //var s = new RepositoryService();
            //var w = await s.LoadAsync<List<WatchListEntry>>(fileName);
            //Assert.Equal(watchListEntries.Count, w.Count);
        }
    }
}