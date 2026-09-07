using Xunit;
using System.Text;
using Mko.Cryptoseeker.Services.RepositoryService;
using Binance.Net.Clients;
using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Services.TickerService.Logic;
using OKX.Net.Clients;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Services.TickerService.Clients;
using Mko.CryptoSeeker.Test;
using CryptoExchange.Net.Interfaces.CommonClients;
using static System.Net.Mime.MediaTypeNames;
using System.Xml.Linq;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;

namespace Mko.CryptoSeeker.Services.TickerService.Tests
{
    public class MarketDataCoinGeckoTests
    {
        MarketDataClientCoinGecko client;

        public MarketDataCoinGeckoTests()
        {
            client = new MarketDataClientCoinGecko(TestHelper.GetRepository());
        }

        [Fact()]
        public async void GetCoinsAsyncTest()
        {
            var coinGekoEntries = await client.GetCoinsData(300);
            var rm = new RepostitoryMessage<IEnumerable<WatchListEntry>> { ActionType = ActionTypeEnum.Save, DataType = DataTypeEnum.WatchList, Data = coinGekoEntries, Params = new Dictionary<string, object> { { "Categorie", "Coingeko" } } };
            var repositoryService = TestHelper.GetRepository();
            repositoryService.Execute(rm);

            Assert.NotNull(coinGekoEntries);
            var watchListService = new WatchListService(new RepositoryService(TestHelper.GetAppConfiguration()));
            var watchlist = await watchListService.LoadWatchlistAsync();
            foreach (var wlOld in watchlist)
            {
                var coinGekoEntry = coinGekoEntries.FirstOrDefault(y => y.Name.ToLower() == wlOld.Name.ToLower());
                if (coinGekoEntry == null) { continue; }                
                
                wlOld.Rank = coinGekoEntry.Rank;
                wlOld.Name = coinGekoEntry.Name;
                wlOld.GenesisDate = coinGekoEntry.GenesisDate;
                wlOld.Image = coinGekoEntry.Image;
                wlOld.AvailableOnExchanges = coinGekoEntry.AvailableOnExchanges;
                wlOld.Exchange = coinGekoEntry.Exchange;
            }
            var result = await watchListService.SaveWatchlistAsync(watchlist);
        }

       


    }
}