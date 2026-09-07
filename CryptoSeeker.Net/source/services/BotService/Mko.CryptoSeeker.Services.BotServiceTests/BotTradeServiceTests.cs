using Xunit;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Extensions;
using Assert = Xunit.Assert;
using Mko.CryptoSeeker.Test;
using Mko.CryptoSeeker.Services.TickerService;
using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.Controls.Ticker.Pages;
using CryptoExchange.Net.CommonObjects;

namespace Mko.CryptoSeeker.Services.BotService.Tests
{
	public class BotTradeServiceTests
	{
		AppConfiguration AppConfig;
		ISymbolDataService SymbolService;

		[Fact()]
		public void InitAndLoadDataTest()
		{
			AppConfig = AppConfiguration.LoadAppConfiguration();
			SymbolService = TestHelper.GetSymbolDataService();

			BotServiceConfig config = CreateNewConfig();
			var service = new BotService(TestHelper.GetRepository(), SymbolService);
			service.Init(config);
			Assert.Equal(2, config.CandleSeries.Count);
			var mindate = config.CandleSeries.First(x => x.Key == TimeIntervals.Minute).Value?.Min(x => x.OpenTime);
			var maxdate = config.CandleSeries.First(x => x.Key == TimeIntervals.Minute).Value?.Max(x => x.OpenTime);
			Assert.Equal(config.StartDate, mindate);
			Assert.Equal(config.EndDate, maxdate);
			Assert.NotNull(config.BotServiceResult);
			Assert.NotNull(config.BotServiceResult.Orders);
			Assert.NotNull(config.BotServiceResult.Trades);
			Assert.NotNull(config.BotServiceResult.Assets);
		}

		[Fact()]
		public void CalculateBotTest()
		{
			Xunit.Assert.Fail("This test needs an implementation");
		}

		[Fact()]
		public void CalculateTickTest()
		{
			Xunit.Assert.Fail("This test needs an implementation");
		}

		

		private BotServiceConfig CreateNewConfig()
		{
			return new BotServiceConfig
			{
				Id = Guid.NewGuid(),
				Exchange = ExchangeEnum.Binance,
				Symbol = "BTC",
				ExCurrency = "USDT",
				StartDate = new DateTime(2025,1,1),
				EndDate = new DateTime(2025,1,31, 23,59,00),
				StrategyParams = new Dictionary<string, dynamic>
					{
						{ BotServiceConfig.StrategyParamNames.CandleSeriesIntervals, new List<string>{TimeIntervals.Minute, TimeIntervals.Hour } },
					},
				CalculateBot = CalculateBot,
				CalculateTick = CalculateTick
				
			};
		}

		private void CalculateTick(BotServiceConfig config)
		{

			for (int i = config.CurrentIndex- 5; i <= config.CurrentIndex ; i--)
			{

			}


			throw new NotImplementedException();
		}

		private void CalculateBot(BotServiceConfig config)
		{
			int tp = 0;
			int sl = 0;
			int buy = 0;
			var trades = new List<DomainModel.Trade>();
			

			var candles = config.CandleSeries.First(x => x.Key == TimeIntervals.Minute).Value;
			for (int i = 5; i < candles.Length; i++)
			{
				config.CurrentIndex = i;
				config.CalculateTick?.Invoke(config);
			}



			


		}
	}
}