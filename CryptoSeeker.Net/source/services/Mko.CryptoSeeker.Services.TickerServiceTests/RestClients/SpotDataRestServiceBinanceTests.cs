using Xunit;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Test;
using Mko.CryptoSeeker.Services.TickerService;

namespace Mko.CryptoSeeker.Services.TickerServiceTests.Clients
{
    public class SpotDataRestServiceBinanceTests
    {
        SpotDataService spotClient;

        public SpotDataRestServiceBinanceTests()
        {
            spotClient = TestHelper.GetSpotDataServiceOnlyBinance();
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
            var x = await spotClient.GetPriceAsync("BTCUSDT", DomainModel.Enums.ExchangeEnum.Binance);
            Assert.NotNull(x);
        }

        [Fact()]
        public async void GetAllTradesFromBinance()
        {

            //var symbols = new List<String> { "ASTRUSDT", "AMPUSDT", "BAKEUSDT", "CAKEUSDT", "SOLUSDT", "LDOUSDT", "APTUSDT", "JUVUSDT", "BLZUSDT", "BEAMXUSDT", "RIFUSDT", "WINGUSDT", "STRAXUSDT", "RUNEUSDT", "FIDAUSDT", "MKRUSDT", "AUCTIONUSDT", "ILVUSDT", "RNDRUSDT", "INJUSDT", "MBLUSDT", "FLUXUSDT", "ARKUSDT", "STXUSDT", "BARUSDT", "ATMUSDT", "DEXEUSDT", "BETAUSDT" };
            //           var symbols = new List<String> { "RIFUSDT"};
            var symbols = new List<string> { "SOLUSDT" };

            var s = TestHelper.GetSpotDataService();
            s.IsOfflineMode = false;

            foreach (var item in symbols)
            {
                var maxStartTime = new DateTime(2020, 1, 1);
                for (var i = 1; i <= 6; i++)
                {
                    var startTime = new DateTime(2023, 7, 1).AddMonths(i);
                    if (maxStartTime > startTime)
                    {
                        startTime = maxStartTime.AddMinutes(-1);
                    }
                    var x = await s.GetTradesAsync(item, startTime);


                    if (x != null && x.Count() > 0)
                    {
                        var lastTime = x.Max(y => y.TradeTime);
                        if (lastTime == maxStartTime)
                        {
                            i = 7;
                        }
                        maxStartTime = lastTime;
                    }

                }
            }



        }

        [Fact()]
        public async void GetAllOrdersFromBinance()
        {
            var result = await spotClient.GetOrdersAsync("THETAUSDT");
            Assert.NotNull(result);
            var openOrders = result.Where(x => x.Status == DomainModel.Enums.OrderStatusEnum.Active );
        }



        //[Fact()]
        //public async void GetCalculateTradesAsyncTest()
        //{
        //    var startTime = DateTime.Now.AddDays(-1360); //new DateTime(2023, 1, 1);
        //    SpotDataService s = TestHelper.GetSpotDataServiceOnlyBinance();
        //    s.IsOfflineMode = false;
        //    var symbol = "BEAMXUSDT";
        //    var x = (await s.GetTradesAsync(symbol, startTime));
        //    var z = x;
        //    var a = new Asset() { Symbol = symbol};
        //    var assets = await s.CalulateBalanceByTrades(a, z);

        //    var last = assets.Last();
        //}

        //[Fact()]
        //public async void GetTradesAsyncTest()
        //{
        //    //var symbols = new List<String> { "ASTRUSDT", "AMPUSDT", "BAKEUSDT", "CAKEUSDT", "SOLUSDT", "LDOUSDT", "APTUSDT", "JUVUSDT", "BLZUSDT", "BEAMXUSDT", "RIFUSDT", "WINGUSDT", "STRAXUSDT", "RUNEUSDT", "FIDAUSDT", "MKRUSDT", "AUCTIONUSDT", "ILVUSDT", "RNDRUSDT", "INJUSDT", "MBLUSDT", "FLUXUSDT", "ARKUSDT", "STXUSDT", "BARUSDT", "ATMUSDT", "DEXEUSDT", "BETAUSDT" };
        //    var symbols = new List<String> { "RIFUSDT" };

        //    SpotDataService s = TestHelper.GetSpotDat();
        //    var x = await s.GetTradesAsync("RIFUSDT");
        //}
    }
}