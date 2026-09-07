using Xunit;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Test;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Extensions;
using Mko.Cryptoseeker.Services.RepositoryService;
using Mko.Cryptoseeker.Contracts;
using Bybit.Net.Objects.Models.V5;
using System.Diagnostics;
using Bybit.Net.Enums;
using CryptoExchange.Net.CommonObjects;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Mko.CryptoSeeker.Controls.Ticker.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mko.CryptoSeeker.Services.TickerService.Tests
{
    public class BacktestServiceTest
    {
        AppConfiguration AppConfig = AppConfiguration.LoadAppConfiguration();

        SymbolDataService SymbolService = TestHelper.GetSymbolDataService();

        BackTestService BtService { get; set; }

        bool IsLoaded = false;

        public BacktestServiceTest()
        {
            AppConfig = AppConfiguration.LoadAppConfiguration();

            SymbolService = TestHelper.GetSymbolDataService();

            BtService = new BackTestService(TestHelper.GetRepository(), TestHelper.GetSymbolDataService(), TestHelper.GetSpotDataServiceOnlyBinance());


        }

        [Theory]
        [InlineData("SOLUSDT")]
        public async void CalculateBotTest(string symbol)
        {
            var startTime = new DateTime(2024, 1, 1);
            var endTime = new DateTime(2024, 1, 2).AddSeconds(-1);

            var backtest = new BackTestBot
            {
                BotConfig = new BotConfig
                {
                    Symbol = symbol,
                    StartDate = startTime,
                    EndDate = endTime,
                    ExAmount = 100,
                    ExCurrency = "USDT",
                    BreakEvenPercent = 0.3,
                    MaxDrawDownPercent = 0.5,
                }
            };

            if (IsLoaded == false || (IsLoaded == true && BtService.Symbol != symbol))
            {
                //startTime = new DateTime(startTime.Year, startTime.Month, startTime.Day);
                IsLoaded = BtService.Load(symbol, startTime, endTime).Result;
            }


            var bt = (BackTestBot)await BtService.CalculateBot(backtest);
            var last = bt.Assets.LastOrDefault();






        }


        [Theory]
        [InlineData("JASMYUSDT", 22, 16, 0.020029, 0.024395, 12)]
        public async void Backtest(string symbol, int days, int hours, double min, double max, int lines)
        {
            var startTime = DateTime.Now.AddDays(-22).AddHours(-17);
            var botConfig = new GridBotConfig
            {
                High = 0.024395,
                Low = 0.020029,
                ExAmount = 1110,
                GridLines = 12, //(int)((BtService.Max - BtService.Min) / BtService.AvgDelta1h),
                StartDate = startTime,
                EndDate = DateTime.Now,
                Symbol = "JASMYUSDT",

            };

            if (IsLoaded == false || (IsLoaded == true && BtService.Symbol != symbol))
            {
                //startTime = new DateTime(startTime.Year, startTime.Month, startTime.Day);
                IsLoaded = BtService.Load(botConfig).Result;
            }


            var bt = (BackTestGridBot)await BtService.CalculateGridBot(botConfig);
            var last = bt.Assets.LastOrDefault();






        }

        [Theory]
        [InlineData("SOLUSDT", 30, 0, 80)]
        // [InlineData("JASMYUSDT", 22, 15, 90)]
        public async void FindRangeTest(string symbol, int days, int hours, int candlesInRange)
        {
            var startTime = DateTime.Now.AddDays(-days).AddHours(-hours);
            var botConfig = new GridBotConfig
            {
                StartDate = startTime,
                EndDate = DateTime.Now,
                Symbol = symbol,
                ExAmount = 1000

            };

            if (IsLoaded == false || (IsLoaded == true && BtService.Symbol != symbol))
            {
                //startTime = new DateTime(startTime.Year, startTime.Month, startTime.Day);
                IsLoaded = BtService.Load(botConfig).Result;
            }

            botConfig.High = BtService.Max;
            botConfig.Low = BtService.Min;
            botConfig.GridLines = 5;

            var bt = (BackTestGridBot)await BtService.CalculateGridBot(botConfig);


            if (IsLoaded == false || (IsLoaded == true && BtService.Symbol != symbol))
            {
                //startTime = new DateTime(startTime.Year, startTime.Month, startTime.Day);
                IsLoaded = BtService.Load(botConfig).Result;
            }


            botConfig = (GridBotConfig)await BtService.CalculateRange(candlesInRange, botConfig);

            var bt1 = (BackTestGridBot)await BtService.CalculateGridBot(botConfig);
            var results = new BackTestGridBot[40];
            double maxProfitPercent = 0.0;
            int optimumGridLines = 0;
            for (int i = 5; i < 40; i++)
            {
                botConfig.GridLines = i;
                var bt2 = (BackTestGridBot)await BtService.CalculateGridBot(botConfig);
                results[i] = bt2;
                if ((double)bt2.ProfitPercent > maxProfitPercent)
                {
                    maxProfitPercent = (double)bt2.ProfitPercent;
                    optimumGridLines = i;
                }
                Debug.WriteLine($"{botConfig.GridLines}\t{bt2.ProfitPercent}");
            }

            for (int i = 5; i < 40; i++)
            {
                Debug.WriteLine($"{results[i].Orderlines.Length - 1}\t{results[i].Orderlines[0].Price}\t{results[i].Orderlines[results[i].Orderlines.Count() - 1].Price}\t{results[i].ProfitPercent}");
            }


        }

        [Theory]
        [InlineData("NEARUSDT", 30, 0, 90)]
        public async void FindRangeTestBONK(string symbol, int days, int hours, int candlesInRange)
        {
            var startTime = DateTime.Now.AddDays(-days).AddHours(-hours);
            var botConfig = new GridBotConfig
            {
                StartDate = startTime,
                EndDate = DateTime.Now,
                Symbol = symbol,
                ExAmount = 1000

            };

            if (IsLoaded == false || (IsLoaded == true && BtService.Symbol != symbol))
            {
                //startTime = new DateTime(startTime.Year, startTime.Month, startTime.Day);
                IsLoaded = BtService.Load(botConfig).Result;
            }

            botConfig.High = BtService.Max;
            botConfig.Low = BtService.Min;
            botConfig.GridLines = 5;

            var bt = (BackTestGridBot)await BtService.CalculateGridBot(botConfig);


            if (IsLoaded == false || (IsLoaded == true && BtService.Symbol != symbol))
            {
                //startTime = new DateTime(startTime.Year, startTime.Month, startTime.Day);
                IsLoaded = BtService.Load(botConfig).Result;
            }


            botConfig = (GridBotConfig)await BtService.CalculateRange(candlesInRange, botConfig);

            var bt1 = (BackTestGridBot)await BtService.CalculateGridBot(botConfig);
            var results = new BackTestGridBot[40];
            double maxProfitPercent = 0.0;
            int optimumGridLines = 0;
            for (int i = 5; i < 40; i++)
            {
                botConfig.GridLines = i;
                var bt2 = (BackTestGridBot)await BtService.CalculateGridBot(botConfig);
                results[i] = bt2;
                if ((double)bt2.ProfitPercent > maxProfitPercent)
                {
                    maxProfitPercent = (double)bt2.ProfitPercent;
                    optimumGridLines = i;
                }
                Debug.WriteLine($"{botConfig.GridLines}\t{bt2.ProfitPercent}");
            }

            for (int i = 5; i < 40; i++)
            {
                Debug.WriteLine($"{results[i].Orderlines.Length - 1}\t{results[i].Orderlines[0].Price}\t{results[i].Orderlines[results[i].Orderlines.Count() - 1].Price}\t{results[i].ProfitPercent}");
            }


            botConfig.High = 0.0000290783;
            botConfig.Low = 0.0000221328;
            botConfig.GridLines = 9;

            var bt9 = (BackTestGridBot)await BtService.CalculateGridBot(botConfig);
        }


    }
}