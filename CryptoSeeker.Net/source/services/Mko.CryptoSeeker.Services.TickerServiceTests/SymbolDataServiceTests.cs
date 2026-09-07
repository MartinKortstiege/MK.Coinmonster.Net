using Xunit;
using Mko.CryptoSeeker.Services.TickerService;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Binance.Net.Clients;
using CryptoExchange.Net.Authentication;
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
            BinanceRestClient binanceRestClient = TestHelper.GetBinanceClient();
            IRepositoryService repository = new RepositoryService(TestHelper.GetAppConfiguration());
            var s = new SymbolDataService(binanceRestClient, repository, TestHelper.GetAppConfiguration());
            var x = await s.GetSymbolPriceAsync("BTCUSDT", new TimeSpan(0, 1, 0), new DateTime(2024, 1, 01), null);
        }

        

        [Fact()]
        public void GetSymbolPriceAsyncTest()
        {
            Assert.True(false, "This test needs an implementation");
        }
    }
}