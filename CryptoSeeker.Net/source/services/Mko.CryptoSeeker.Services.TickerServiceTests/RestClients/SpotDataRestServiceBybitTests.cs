using Xunit;
using Mko.CryptoSeeker.Services.TickerService;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Test;

namespace Mko.CryptoSeeker.Services.TickerServiceTests.Clients
{
    public class SpotDataRestServiceBybitTests
    {
        SpotDataService spotClient;

        public SpotDataRestServiceBybitTests()
        {
            spotClient = TestHelper.GetSpotDataServiceOnlyBybit();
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
            var x = await spotClient.GetPriceAsync("BTCUSDT", ExchangeEnum.Bybit);
            Assert.NotNull(x);
        }

        [Fact()]
        public async void GetByBitRestClientTradesAsyncTest()
        {
            var client = TestHelper.GetBybitClient();
            var result = await client.V5Api.Trading.GetUserTradesAsync(Bybit.Net.Enums.Category.Spot);
            Assert.True(result.Success);
        }

        [Fact()]
        public async void GetAllOrdersFromBybit()
        {
            var result = await spotClient.GetOrdersAsync("NearUSDT");
            Assert.NotNull(result);

        }


        //[Fact()]
        //public async void GetTradesAsyncTest()
        //{
        //    var pairSymbol = "INJUSDT";
        //    var s = TestHelper.GetSpotDataServiceOnlyBybit();
        //    //var x = (await s.GetTradesAsync(pairSymbol, new DateTime(2024, 3, 18, 5, 0, 0))).Where(a => a.TradeTime >= new DateTime(2024, 3, 18, 5, 0, 0));
        //    var x = (await s.GetTradesAsync(pairSymbol, new DateTime(2023, 3, 18, 5, 0, 0)));
        //    var asset = new Asset { Symbol = pairSymbol };
        //    var a = await s.CalulateBalanceByTrades(asset, x);
        //    //var x1 = (await s.GetTradesAsync("DYDXUSDT", new DateTime(2024, 2, 4, 15, 30, 0))).Where(d => d.TradeTime < new DateTime(2024,2,10,12,51,0));
        //    //var asset1 = new Asset { Symbol = "DYDXUSDT", CurrentPrice = 2.957M };
        //    //s.CalulateBalanceByTrades(asset1, x1);
        //    var lastAsset = a;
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