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
using Mko.CryptoSeeker.Controls.Ticker.Pages;
using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.Contracts;
using CryptoExchange.Net.CommonObjects;
using System.Diagnostics;

namespace Mko.CryptoSeeker.Services.TickerService.Tests
{
    public class BotTradeServiceTests
    {
        private readonly IRepositoryService _repositoryService;
        private readonly ISymbolDataService _symbolDataService;
        private readonly ISpotDataService _spotDataService;
        private AppConfiguration _appConfig;

        public BotTradeServiceTests()
        {
            AppConfiguration _appConfig = AppConfiguration.LoadAppConfiguration();
            _repositoryService = TestHelper.GetRepository();
            _symbolDataService = TestHelper.GetSymbolDataService();
            _spotDataService = TestHelper.GetSpotDataServiceOnlyBinance();

        }

        [Fact]
        public async Task BackTest_ShouldReturnBackTestBot()
        {
            // Arrange
            var botConfig = new BotConfig
            {
                Symbol = "BTC",
                ExCurrency = "USDT",
                StartDate = new DateTime(2024, 1, 1),
                EndDate = new DateTime(2024, 6, 30),
                Direction = BotConfig.BotDirectionEnum.Buy,
                ExAmount = 100,
            };

            var tickerService = new BotTradeService(_repositoryService, _symbolDataService, _spotDataService);

            // Act
            await tickerService.Load(botConfig);
            var result = await tickerService.BackTest();

            // Assert
            Assert.NotNull(result);

            //SpotDataService s = TestHelper.GetSpotDataService();
            //s.IsOfflineMode = true;
            var trades = result.Trades.ToList();
            var a = new Asset { Symbol = botConfig.Symbol };
            var currentPrice = _spotDataService.GetPriceAsync(botConfig.PairSymbol, trades.First().Exchange).Result;
            var assets = Logic.Trading.CalulateBalanceByTrades(a, trades, currentPrice).ToArray();
            var profit = (double)(assets[assets.Count() - 1].ExchangeProfitRealizedSum);
            var profitPercent = profit / (botConfig.ExAmount);
            var transactions = trades.Count;
            var sells = trades.Where(x => !x.IsBuyer).Count();


            // Add more assertions as needed
        }
        //public class BotTradeServiceTests
        //{
        //    AppConfiguration AppConfig = AppConfiguration.LoadAppConfiguration();

        //    SymbolDataService SymbolService = TestHelper.GetSymbolDataService();

        //    BackTestService BtService { get; set; }

        //    bool IsLoaded = false;

        //    public BotTradeServiceTests()
        //    {
        //        AppConfig = AppConfiguration.LoadAppConfiguration();

        //        SymbolService = TestHelper.GetSymbolDataService();

        //        BtService = new BackTestService(TestHelper.GetRepository(), TestHelper.GetSymbolDataService(), TestHelper.GetSpotDataServiceOnlyBinance());


        //    }

        //    [Theory]
        //    [InlineData("JASMYUSDT", 22, 16, 0.020029, 0.024395, 12)]
        //    public async void Backtest(string symbol, int days, int hours, double min, double max, int lines)
        //    {
        //        var startTime = DateTime.Now.AddDays(-22).AddHours(-17);
        //        var botConfig = new GridBotConfig
        //        {
        //            High = 0.024395,
        //            Low = 0.020029,
        //            ExAmount = 1110,
        //            GridLines = 12, //(int)((BtService.Max - BtService.Min) / BtService.AvgDelta1h),
        //            StartDate = startTime,
        //            EndDate = DateTime.Now,
        //            Symbol = "JASMYUSDT",

        //        };

        //        if (IsLoaded == false || (IsLoaded == true && BtService.Symbol != symbol))
        //        {
        //            //startTime = new DateTime(startTime.Year, startTime.Month, startTime.Day);
        //            IsLoaded = BtService.Load(botConfig).Result;
        //        }


        //        var bt = (BackTest)await BtService.CalculateGridBot(botConfig);
        //        var last = bt.Assets.LastOrDefault();






        //    }
        //}
        [Fact]
        public async Task GetResistancZonesCandles_ShouldReturnCorrectCandles()
        {
            // Arrange
            var klines = new Memory<Candle>(new[]
            {
                new Candle { ClosePrice = (decimal)66 }, //max
                new Candle { ClosePrice = (decimal)64.5 }, //
                new Candle { ClosePrice = (decimal)64.5 }, //
                new Candle { ClosePrice = (decimal)63.3 }, //min
                new Candle { ClosePrice = (decimal)64 }, //max
                new Candle { ClosePrice = (decimal)62 }, //
                new Candle { ClosePrice = (decimal)61 }, //
                new Candle { ClosePrice = (decimal)60 }, //
                new Candle { ClosePrice = (decimal)59.7 }, //min
                new Candle { ClosePrice = (decimal)60.6 },
                new Candle { ClosePrice = (decimal)61 },
                new Candle { ClosePrice = (decimal)63.1 }, //max
                new Candle { ClosePrice = (decimal)62.9 },//min
                new Candle { ClosePrice = (decimal)63 },//max
                new Candle { ClosePrice = (decimal)62.4 },//min
                new Candle { ClosePrice = (decimal)62.8 },
                new Candle { ClosePrice = (decimal)64.2 },
                new Candle { ClosePrice = (decimal)64.9 },
                new Candle { ClosePrice = (decimal)66.1 },
                new Candle { ClosePrice = (decimal)66.4 },
                new Candle { ClosePrice = (decimal)66.5 },
                new Candle { ClosePrice = (decimal)67 },//max
            });

            var expectedCandles = new List<Candle>
            {
                new Candle { ClosePrice = (decimal)66 }, //max
                new Candle { ClosePrice = (decimal)63.3 }, //min
                new Candle { ClosePrice = (decimal)64 }, //max
                new Candle { ClosePrice = (decimal)59.7 }, //min
                new Candle { ClosePrice = (decimal)63.1 }, //max
                new Candle { ClosePrice = (decimal)62.9 },//min
                new Candle { ClosePrice = (decimal)63 },//max
                new Candle { ClosePrice = (decimal)62.4 },//min
                
                new Candle { ClosePrice = (decimal)67 },//max
            };

            var btService = new BackTestService(TestHelper.GetRepository(), TestHelper.GetSymbolDataService(), TestHelper.GetSpotDataServiceOnlyBinance());
            // Act
            var result = await btService.GetResistancZonesCandles(klines, DomainModel.Enums.PriceTypeEnum.Close);
            Debug.WriteLine("--------------------------------");
            // Assert
            //Assert.Equal(expectedCandles.Count, result.Count);
            for (int i = 0; i < expectedCandles.Count; i++)
            {
                Debug.WriteLine($"Expected: {expectedCandles[i].ClosePrice}, Actual: {result[i].ClosePrice}");
                //Assert.Equal(expectedCandles[i].ClosePrice, result[i].ClosePrice);
            }
        }
    }
}


