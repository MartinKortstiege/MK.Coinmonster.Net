using Xunit;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Test;

namespace Mko.CryptoSeeker.Services.TickerService.Tests
{
    public class SpotDataServiceAllTests
    {
        [Fact()]
        public async void GetBalanceTest()
        {

            SpotDataService s = TestHelper.GetSpotDataService();
            var x = await s.GetBalancecAsync();
            Assert.NotNull(x);
            Assert.Equal("USDT", x.ExchangeCurrency);
        }

        [Fact()]
        public async void GetBalancesTest()
        {
            SpotDataService s = TestHelper.GetSpotDataService();
            var x = await s.GetBalancecsAsync();
        }

        [Fact()]
        public async void GetBalancesxxTest()
        {
            var ba1 = TestHelper.LoadFile<List<BalanceAsset>>(@"C:\Daten\TradingTool\Data\Balance\Balance_2024_07_11_21_45.json");
            var ba2 = TestHelper.LoadFile<List<BalanceAsset>>(@"C:\Daten\TradingTool\Data\Balance\Balance_2024_07_12_21_01.json");
            var b1 = new Balance(ba1.Max(x => x.Timestamp), "USDT", ba1);
            var b2 = new Balance(ba2.Max(x => x.Timestamp), "USDT", ba2);
            var b = new List<Balance> { b1, b2 };
            var filePath = @"C:\Daten\TradingTool\Data\Balance\Balances.json";
            if(File.Exists(filePath))
            {
                File.Delete(filePath);
            }
            TestHelper.SaveFile(b, filePath);
        }

        [Fact()]
        public async void GetAllOrdersFromBinance()
        {

            //var symbols = new List<String> { "ASTRUSDT", "AMPUSDT", "BAKEUSDT", "CAKEUSDT", "SOLUSDT", "LDOUSDT", "APTUSDT", "JUVUSDT", "BLZUSDT", "BEAMXUSDT", "RIFUSDT", "WINGUSDT", "STRAXUSDT", "RUNEUSDT", "FIDAUSDT", "MKRUSDT", "AUCTIONUSDT", "ILVUSDT", "RNDRUSDT", "INJUSDT", "MBLUSDT", "FLUXUSDT", "ARKUSDT", "STXUSDT", "BARUSDT", "ATMUSDT", "DEXEUSDT", "BETAUSDT" };
                        var symbols = new List<String> { "RUNEUSDT"};

            SpotDataService s = TestHelper.GetSpotDataService();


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
                    var x = await s.GetOrdersAsync(item, startTime);


                    if (x != null && x.Count() > 0)
                    {
                        var lastTime = x.Max(y => y.Timestamp);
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
        public async void GetAllTradesFromBinance()
        {

           //var symbols = new List<String> { "ASTRUSDT", "AMPUSDT", "BAKEUSDT", "CAKEUSDT", "SOLUSDT", "LDOUSDT", "APTUSDT", "JUVUSDT", "BLZUSDT", "BEAMXUSDT", "RIFUSDT", "WINGUSDT", "STRAXUSDT", "RUNEUSDT", "FIDAUSDT", "MKRUSDT", "AUCTIONUSDT", "ILVUSDT", "RNDRUSDT", "INJUSDT", "MBLUSDT", "FLUXUSDT", "ARKUSDT", "STXUSDT", "BARUSDT", "ATMUSDT", "DEXEUSDT", "BETAUSDT" };
            //           var symbols = new List<String> { "RIFUSDT"};
            var symbols = new List<String> { "SOLUSDT" };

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
        public async void GetTradesAsyncTest()
        {
            //var symbols = new List<String> { "ASTRUSDT", "AMPUSDT", "BAKEUSDT", "CAKEUSDT", "SOLUSDT", "LDOUSDT", "APTUSDT", "JUVUSDT", "BLZUSDT", "BEAMXUSDT", "RIFUSDT", "WINGUSDT", "STRAXUSDT", "RUNEUSDT", "FIDAUSDT", "MKRUSDT", "AUCTIONUSDT", "ILVUSDT", "RNDRUSDT", "INJUSDT", "MBLUSDT", "FLUXUSDT", "ARKUSDT", "STXUSDT", "BARUSDT", "ATMUSDT", "DEXEUSDT", "BETAUSDT" };
            var symbols = new List<String> { "RIFUSDT" };

            SpotDataService s = TestHelper.GetSpotDataService();
            var x = await s.GetTradesAsync("RIFUSDT");
        }
    }
}