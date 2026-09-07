using Xunit;
using System.Text;
using Mko.Cryptoseeker.Services.RepositoryService;
using Binance.Net.Clients;
using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using OKX.Net.Clients;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Services.TickerService.Clients;
using Mko.CryptoSeeker.Test;
using Mko.CryptoSeeker.Services.TickerService;

namespace Mko.CryptoSeeker.Services.TickerServiceTests.Clients
{
    public class SpotDataRestServiceOkxTests
    {
        SpotDataService spotClient;

        public SpotDataRestServiceOkxTests()
        {
            spotClient = TestHelper.GetSpotDataServiceOnlyOkx();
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
            var x = await spotClient.GetPriceAsync("BTCUSDT", ExchangeEnum.OKX);
            Assert.NotNull(x);
        }

        [Fact()]
        public async void GetAllOrdersFromOkx()
        {
            var result = await spotClient.GetOrdersAsync(null);
            Assert.NotNull(result);

        }

        //[Fact()]
        //public async void GetTradesAsyncTest()
        //{
        //    var pairSymbol = "BTCUSDT";
        //    var s = TestHelper.GetSpotDataServiceOnlyOkx();
        //    //var x = (await s.GetTradesAsync(pairSymbol, new DateTime(2024, 3, 18, 5, 0, 0))).Where(a => a.TradeTime >= new DateTime(2024, 3, 18, 5, 0, 0));
        //    var x = (await s.GetTradesAsync(pairSymbol, new DateTime(2023, 3, 18, 5, 0, 0)));
        //    var asset = new Asset { Symbol = pairSymbol };
        //    var a = await s.CalulateBalanceByTrades(asset, x);
        //    //var x1 = (await s.GetTradesAsync("DYDXUSDT", new DateTime(2024, 2, 4, 15, 30, 0))).Where(d => d.TradeTime < new DateTime(2024,2,10,12,51,0));
        //    //var asset1 = new Asset { Symbol = "DYDXUSDT", CurrentPrice = 2.957M };
        //    //s.CalulateBalanceByTrades(asset1, x1);
        //    var lastAsset = a.Last();
        //}

        //[Fact()]
        //public async void SpotDataServiceTest()
        //{
        //    OKXRestClient okxRestClient = TestHelper.GetOkxClient();
        //    IRepositoryService repository = new RepositoryService(new DomainModel.AppConfiguration { DataPath = TestHelper.GetDataPath() });
        //    var balanceInfo = (await okxRestClient.UnifiedApi.Account.GetAccountBalanceAsync());
        //    // var spotAccountInfo = (await okxRestClient.UnifiedApi.Account.GetAccountPositionsAsync());
        //    var client = okxRestClient;
        //    var tradeInfo = (await okxRestClient.UnifiedApi.Trading.GetUserTradesAsync());


        //    //var s = new SpotDataService(okxRestClient, repository);
        //    //var x = await s.GetBalancecAsync();
        //}

        //[Fact()]
        //public async void GetAllOrdersFromBinance()
        //{

        //    //var symbols = new List<String> { "ASTRUSDT", "AMPUSDT", "BAKEUSDT", "CAKEUSDT", "SOLUSDT", "LDOUSDT", "APTUSDT", "JUVUSDT", "BLZUSDT", "BEAMXUSDT", "RIFUSDT", "WINGUSDT", "STRAXUSDT", "RUNEUSDT", "FIDAUSDT", "MKRUSDT", "AUCTIONUSDT", "ILVUSDT", "RNDRUSDT", "INJUSDT", "MBLUSDT", "FLUXUSDT", "ARKUSDT", "STXUSDT", "BARUSDT", "ATMUSDT", "DEXEUSDT", "BETAUSDT" };
        //                var symbols = new List<String> { "RUNEUSDT"};

        //    BinanceRestClient binanceRestClient = TestHelper.GetBinanceClient();
        //    IRepositoryService repository = new RepositoryService();
        //    var s = new SpotDataService(binanceRestClient, repository);


        //    foreach (var item in symbols)
        //    {
        //        var maxStartTime = new DateTime(2020, 1, 1);
        //        for (var i = 1; i <= 6; i++)
        //        {
        //            var startTime = new DateTime(2023, 7, 1).AddMonths(i);
        //            if (maxStartTime > startTime)
        //            {
        //                startTime = maxStartTime.AddMinutes(-1);
        //            }
        //            var x = await s.GetOrdersAsync(item, startTime);


        //            if (x != null && x.Count() > 0)
        //            {
        //                var lastTime = x.Max(y => y.Timestamp);
        //                if (lastTime == maxStartTime)
        //                {
        //                    i = 7;
        //                }
        //                maxStartTime = lastTime;
        //            }

        //        }
        //    }



        //}

        //[Fact()]
        //public async void GetAllTradesFromBinance()
        //{

        //   // var symbols = new List<String> { "ASTRUSDT", "AMPUSDT" };//, "BAKEUSDT", "CAKEUSDT", "SOLUSDT", "LDOUSDT", "APTUSDT", "JUVUSDT", "BLZUSDT", "BEAMXUSDT", "RIFUSDT", "WINGUSDT", "STRAXUSDT", "RUNEUSDT", "FIDAUSDT", "MKRUSDT", "AUCTIONUSDT", "ILVUSDT", "RNDRUSDT", "INJUSDT", "MBLUSDT", "FLUXUSDT", "ARKUSDT", "STXUSDT", "BARUSDT", "ATMUSDT", "DEXEUSDT", "BETAUSDT" };
        //                                                             //           var symbols = new List<String> { "RIFUSDT"};
        //    var symbols = new List<String> { "RUNEUSDT" };

        //    BinanceRestClient binanceRestClient = TestHelper.GetBinanceClient();
        //    IRepositoryService repository = new RepositoryService();
        //    var s = new SpotDataService(binanceRestClient, repository);
        //    s.isOfflineMode = true;

        //    foreach (var item in symbols)
        //    {
        //        var maxStartTime = new DateTime(2020, 1, 1);
        //        for (var i = 1; i <= 6; i++)
        //        {
        //            var startTime = new DateTime(2023, 7, 1).AddMonths(i);
        //            if (maxStartTime > startTime)
        //            {
        //                startTime = maxStartTime.AddMinutes(-1);
        //            }
        //            var x = await s.GetTradesAsync(item, startTime);


        //            if (x != null && x.Count() > 0)
        //            {
        //                var lastTime = x.Max(y => y.TradeTime);
        //                if (lastTime == maxStartTime)
        //                {
        //                    i = 7;
        //                }
        //                maxStartTime = lastTime;
        //            }

        //        }
        //    }



        //}

        //[Fact()]
        //public void GetBalancecAsyncTest()
        //{
        //    Assert.True(false, "This test needs an implementation");
        //}

        //[Fact()]
        //public async void GetOrdersAsyncTest()
        //{
        //    BinanceRestClient binanceRestClient = TestHelper.GetBinanceClient();
        //    IRepositoryService repository = new RepositoryService();
        //    var s = new SpotDataService(binanceRestClient, repository);

        //}

        //[Fact()]
        //public async void GetCalculateTradesAsyncTest()
        //{
        //    BinanceRestClient binanceRestClient = TestHelper.GetBinanceClient();
        //    IRepositoryService repository = new RepositoryService();
        //    var s = new SpotDataService(binanceRestClient, repository);
        //    s.isOfflineMode = false;
        //    var x = await s.GetTradesAsync("BAKEUSDT");
        //    var z = x; //.Where(y => y.TradeTime > new DateTime(2024, 01, 23, 12,0,0));
        //    var a = new Asset();
        //    s.CalulateBalanceByTrades(a, z);
        //}

        //[Fact()]
        //public async void GetTradesAsyncTest()
        //{
        //    //var symbols = new List<String> { "ASTRUSDT", "AMPUSDT", "BAKEUSDT", "CAKEUSDT", "SOLUSDT", "LDOUSDT", "APTUSDT", "JUVUSDT", "BLZUSDT", "BEAMXUSDT", "RIFUSDT", "WINGUSDT", "STRAXUSDT", "RUNEUSDT", "FIDAUSDT", "MKRUSDT", "AUCTIONUSDT", "ILVUSDT", "RNDRUSDT", "INJUSDT", "MBLUSDT", "FLUXUSDT", "ARKUSDT", "STXUSDT", "BARUSDT", "ATMUSDT", "DEXEUSDT", "BETAUSDT" };
        //    var symbols = new List<String> { "SOLUSDT" };

        //    OKXRestClient okxRestClient = TestHelper.GetOkxClient();
        //    var clients = new Dictionary<ExchangeEnum, ISpotRestClient> { { ExchangeEnum.OKX, new OkxSpotClient(okxRestClient) } };
        //    var s = TestHelper.GetSpotDataService();



        //    var x = await s.GetTradesAsync("SOLUSDT");
        //}

        //[Fact()]
        //public async void GetTradesAsyncTest()
        //{
        //    var s = TestHelper.GetSpotDataServiceOnlyOkx();
        //    var x = (await s.GetTradesAsync("BEAMUSDT", new DateTime(2024, 2, 4, 15, 40, 0)));//.Where(d => d.TradeTime > new DateTime(2024,2,8,16,0,0).ToUniversalTime());
        //    var asset = new Asset { Symbol = "BEAMUSDT", CurrentPrice = 0.023188M };
        //    s.CalulateBalanceByTrades(asset, x);
        //    var x1 = (await s.GetTradesAsync("DYDXUSDT", new DateTime(2024, 2, 4, 15, 30, 0))).Where(d => d.TradeTime < new DateTime(2024, 2, 10, 12, 51, 0));
        //    var asset1 = new Asset { Symbol = "DYDXUSDT", CurrentPrice = 2.957M };
        //    s.CalulateBalanceByTrades(asset1, x1);
        //}

        //[Fact()]
        //public async void GetTradesFromMultipleExchangesAsyncTest()
        //{
        //    //var symbols = new List<String> { "ASTRUSDT", "AMPUSDT", "BAKEUSDT", "CAKEUSDT", "SOLUSDT", "LDOUSDT", "APTUSDT", "JUVUSDT", "BLZUSDT", "BEAMXUSDT", "RIFUSDT", "WINGUSDT", "STRAXUSDT", "RUNEUSDT", "FIDAUSDT", "MKRUSDT", "AUCTIONUSDT", "ILVUSDT", "RNDRUSDT", "INJUSDT", "MBLUSDT", "FLUXUSDT", "ARKUSDT", "STXUSDT", "BARUSDT", "ATMUSDT", "DEXEUSDT", "BETAUSDT" };
        //    var symbols = new List<String> { "SOLUSDT" };

        //    OKXRestClient okxRestClient = TestHelper.GetOkxClient();
        //    BinanceRestClient binanceRestClient = TestHelper.GetBinanceClient();
        //    SpotDataService s = TestHelper.GetSpotDataService();
        //    s.IsOfflineMode = true;
        //    var x = (await s.GetTradesAsync("SOLUSDT")).Where(x => x.Exchange == ExchangeEnum.Binance); // && x.TradeTime >= new DateTime(2024, 02, 01,06, 0,0));
        //    var a = new Asset { Symbol = "SOL" };// , Amount = 14.76251M, AvgPriceBuy = 96.62M };
        //    //var a = new Asset { Symbol = "AUCTION" };
        //    s.CalulateBalanceByTrades(a, x);
        //}

        //[Fact()]
        //public async void GetTradesFromOkxAsyncTest()
        //{
        //    //var symbols = new List<String> { "ASTRUSDT", "AMPUSDT", "BAKEUSDT", "CAKEUSDT", "SOLUSDT", "LDOUSDT", "APTUSDT", "JUVUSDT", "BLZUSDT", "BEAMXUSDT", "RIFUSDT", "WINGUSDT", "STRAXUSDT", "RUNEUSDT", "FIDAUSDT", "MKRUSDT", "AUCTIONUSDT", "ILVUSDT", "RNDRUSDT", "INJUSDT", "MBLUSDT", "FLUXUSDT", "ARKUSDT", "STXUSDT", "BARUSDT", "ATMUSDT", "DEXEUSDT", "BETAUSDT" };
        //    var symbols = new List<String> { "SOLUSDT" };

        //    OKXRestClient okxRestClient = TestHelper.GetOkxClient();
        //    var s = new ExchangeClientOkx(okxRestClient);
        //    var trades = await s.GetUserTradesAsync("SOLUSDT");
        //    var sb = new StringBuilder();
        //    sb.AppendLine($"Id\tOrderId\tTradeTime\tIsBuyer\tBaseChangeAmount\tBaseFee\tPrice");
        //    foreach (var t in trades.OrderBy(x => x.TradeTime))
        //    {
        //        sb.AppendLine($"{t.Id}\t{t.OrderId}\t{t.TradeTime}\t{t.IsBuyer}\t{t.BaseChangeAmount}\t{t.BaseFee}\t {t.Price}");
        //    }

        //    File.WriteAllText("P:\\dev\\TradingTool\\Data\\Test.csv", sb.ToString() );
        //}

        //[Fact()]
        //public async void CalculateBotProfitAsyncTest()
        //{
        //    //var symbols = new List<String> { "ASTRUSDT", "AMPUSDT", "BAKEUSDT", "CAKEUSDT", "SOLUSDT", "LDOUSDT", "APTUSDT", "JUVUSDT", "BLZUSDT", "BEAMXUSDT", "RIFUSDT", "WINGUSDT", "STRAXUSDT", "RUNEUSDT", "FIDAUSDT", "MKRUSDT", "AUCTIONUSDT", "ILVUSDT", "RNDRUSDT", "INJUSDT", "MBLUSDT", "FLUXUSDT", "ARKUSDT", "STXUSDT", "BARUSDT", "ATMUSDT", "DEXEUSDT", "BETAUSDT" };
        //    var symbols = new List<String> { "SOLUSDT" };
        //    var b = new GridBotConfig
        //    {

        //        StartDate = new DateTime(2024, 1, 31, 16, 41, 0).ToUniversalTime(),
        //        EndDate = new DateTime(2024, 2, 3, 15, 12, 0).ToUniversalTime(),
        //        BotStatus = GridBotConfig.BotStatusEnum.Ended,
        //        ExAmount = 700,
        //        GridLines = 6,
        //        High = 103.85,
        //        Low = 98.17,
        //        StartPrice = 0.3850,
        //        //StopLossPrice = 8.79,
        //        BepPrice = 0.3855
        //    };
        //    var w = new WatchListEntry
        //    {
        //        Symbol = "SOLUSDT",
        //        BotType = BotTypeEnum.SpotGrid,
        //        Exchange = ExchangeEnum.OKX,
        //        ManagedOn = BotManagedOnEnum.BitsGap,
        //        GridBotConfig = b,
        //    };


        //    OKXRestClient okxRestClient = TestHelper.GetOkxClient();
        //    BinanceRestClient binanceRestClient = TestHelper.GetBinanceClient();
        //    SpotDataService s = TestHelper.GetSpotDataService();
        //    s.IsOfflineMode = true;
        //    var x = (await s.GetTradesAsync(w.Symbol)).Where(x => x.Exchange == w.Exchange 
        //                                        && x.TradeTime >= w.GridBotConfig.StartDate 
        //                                        && x.TradeTime <= w.GridBotConfig.EndDate).OrderBy(x => x.TradeTime); // && x.TradeTime >= new DateTime(2024, 02, 01,06, 0,0));
        //    var a = new Asset { Symbol = w.Symbol.Replace("USDT", "") };// , Amount = 14.76251M, AvgPriceBuy = 96.62M };
        //    //var a = new Asset { Symbol = "AUCTION" };
        //    s.CalulateBalanceByTrades(a, x);
        //}

    }
}