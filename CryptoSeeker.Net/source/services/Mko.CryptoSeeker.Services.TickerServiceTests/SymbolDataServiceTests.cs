using Xunit;
using Mko.CryptoSeeker.Services.TickerService;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Mko.Cryptoseeker.Contracts;
using Mko.Cryptoseeker.Services.RepositoryService;
using Mko.CryptoSeeker.Test;

namespace Mko.CryptoSeeker.Services.TickerService.Tests
{
    public class SymbolDataServiceTests
    {
        [Fact()]
        public async void SymbolDataServiceTest()
        {
            IRepositoryService repository = new RepositoryService(TestHelper.GetAppConfiguration());
            var s = new SymbolDataService(TestHelper.GetApiClient(), repository, TestHelper.GetAppConfiguration());
            var x = await s.GetSymbolPriceAsync("BTCUSDT", new TimeSpan(0, 1, 0), new DateTime(2024, 1, 01), null);
        }

        

        [Fact()]
        public void GetSymbolPriceAsyncTest()
        {
            Assert.True(false, "This test needs an implementation");
        }
    }
}