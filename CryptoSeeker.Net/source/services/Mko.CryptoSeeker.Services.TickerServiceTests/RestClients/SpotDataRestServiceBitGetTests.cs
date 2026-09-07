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
using Mko.CryptoSeeker.Services.TickerService;

namespace Mko.CryptoSeeker.Services.TickerServiceTests.Clients
{
    public class SpotDataRestServiceBitGetTests
    {
        SpotDataService spotClient;

        public SpotDataRestServiceBitGetTests()
        {
            spotClient = TestHelper.GetSpotDataServiceOnlyBitGet();
        }

        [Fact()]
        public async void GetBalancesAsyncTest()
        {
            var x = await spotClient.GetBalancecAsync();
            Assert.NotNull(x);
        }

        [Fact()]
        public async void GetPriceTest()
        {
            var x = await spotClient.GetPriceAsync("TONUSDT", ExchangeEnum.Bitget);
            Assert.NotNull(x);
        }


        [Fact()]
        public async void GetTradesAsyncTest()
        {
            var pairSymbol = "TONUSDT";
            var s = TestHelper.GetSpotDataServiceOnlyBitGet();
            var x = await s.GetTradesAsync(pairSymbol, new DateTime(2024, 8, 18, 5, 0, 0));
            var currentPrice = await s.GetPriceAsync(pairSymbol, ExchangeEnum.Bitget);
            var asset = new Asset { Symbol = pairSymbol.Replace("USDT","") };
            var a = Trading.CalulateBalanceByTrades(asset, x, currentPrice);
            var lastAsset = a.Last();
        }

        [Fact()]
        public async void GetAllOrdersFromBitget()
        {
            var result = await spotClient.GetOrdersAsync("AMPUSDT", new DateTime(2024,8,31), ExchangeEnum.Bitget);
            var buyOrders = result.Where(x => x.Side == OrderSideEnum.Buy);
            var sellOrders = result.Where(x => x.Side == OrderSideEnum.Sell);
            var openBuyOrders = buyOrders.Where(x => x.Status == OrderStatusEnum.Active);
            var closedBuyOrders = buyOrders.Where(x => x.Status == OrderStatusEnum.Filled);
            var openSellOrders = sellOrders.Where(x => x.Status == OrderStatusEnum.Active);
            var closedSellOrders = sellOrders.Where(x => x.Status == OrderStatusEnum.Filled);
            var canceledOrders = result.Where(x => x.Status == OrderStatusEnum.Canceled);
            var countResult = result.Count();
            var countBuyOrders = buyOrders.Count();
            var countSellOrders = sellOrders.Count();
            var countOpenSellOrders = openSellOrders.Count();
            var countClosedSellOrders = closedSellOrders.Count();
            var countOpenBuyOrders = openBuyOrders.Count();
            var countClosedBuyOrders = closedBuyOrders.Count();
            var countCanceledOrders = canceledOrders.Count();


            Assert.NotNull(result);

        }


    }
}