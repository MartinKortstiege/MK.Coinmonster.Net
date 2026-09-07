using CryptoExchange.Net.CommonObjects;
using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Extensions;

namespace Mko.CryptoSeeker.Services.BotService
{
	/// <summary>
	/// Provides a service for managing and executing a trading bot based on predefined strategies and market data.
	/// This service integrates with repository and symbol data services to fetch necessary information for bot operations.
	/// </summary>
	public class BotService : IBotService
	{
		private BotServiceConfig _config;

		/// <summary>
		/// Gets the current configuration for the bot service.
		/// </summary>
		public BotServiceConfig BotServiceConfig { get => _config;  }
		
		IRepositoryService _repoService;
		ISymbolDataService _symbolService;

		/// <summary>
		/// Initializes a new instance of the <see cref="BotService"/> class with specified repository and symbol data services.
		/// </summary>
		/// <param name="repository">The service responsible for data persistence and retrieval.</param>
		/// <param name="symbolService">The service responsible for retrieving symbol price data.</param>
		public BotService(IRepositoryService repository, ISymbolDataService symbolService)
		{
			this._repoService = repository;
			this._symbolService = symbolService;
		}

		/// <summary>
		/// Initializes the bot service with the provided configuration, including loading historical candle data.
		/// This method populates the <see cref="BotServiceConfig.CandleSeries"/> based on the specified intervals and date range.
		/// </summary>
		/// <param name="botServiceConfig">The configuration object containing all parameters required for the bot's operation.</param>
		/// <exception cref="Exception">Thrown when 'CandleSeriesIntervals' is not set in the strategy parameters within the provided configuration.</exception>
		public void Init(BotServiceConfig botServiceConfig)
		{
			_config = botServiceConfig;
			var intervals = botServiceConfig.StrategyParams[BotServiceConfig.StrategyParamNames.CandleSeriesIntervals] as List<string>;
			if (intervals == null) {throw new Exception("CandleSeriesIntervals is not set in the strategy params.");}

			foreach (string interval in intervals)
			{
				var candles = _symbolService.GetSymbolPriceAsync(_config.PairSymbol, interval.GetTimeSpan(), _config.StartDate.AddMinutes(-interval.GetTimeSpanMinutes()-55), _config.EndDate).Result.Where(x => x.OpenTime >= _config.StartDate && x.OpenTime <= _config.EndDate).ToArray();
				botServiceConfig.CandleSeries.Add(interval, candles);
			}
			_config.BotServiceResult = new BotServiceResult();
		}

		/// <summary>
		/// Executes the main bot calculation logic as defined by the <see cref="BotServiceConfig.CalculateBot"/> delegate in the current configuration.
		/// This method typically triggers the primary strategy execution or backtesting.
		/// </summary>
		public void CalculateBot()
		{
			_config.CalculateBot?.Invoke(_config);
		}

		/// <summary>
		/// Executes a single tick calculation for the bot, typically used for real-time or step-by-step processing.
		/// This method invokes the same calculation delegate as <see cref="CalculateBot"/>.
		/// </summary>
		public void CalculateTick()
		{
			_config.CalculateBot?.Invoke(_config);
		}

		
	}
}

