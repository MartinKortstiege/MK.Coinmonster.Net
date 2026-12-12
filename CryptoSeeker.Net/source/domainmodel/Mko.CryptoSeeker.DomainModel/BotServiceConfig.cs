using Mko.CryptoSeeker.DomainModel.Enums;

namespace Mko.CryptoSeeker.DomainModel
{
	/// <summary>
	/// Configuration for the bot service.
	/// </summary>
	public class BotServiceConfig
	{
		/// <summary>
		/// Unique identifier of the bot service.
		/// </summary>
		public Guid Id { get; set; }

		/// <summary>
		/// The start date of the bot service.
		/// </summary>
		public DateTime StartDate { get; set; }

		/// <summary>
		/// The end date of the bot service.
		/// </summary>
		public DateTime EndDate { get; set; }

		/// <summary>
		/// The symbol e.g BTC of the bot service. Not the pair symbol.
		/// </summary>
		public string Symbol { get; set; }

		/// <summary>
		/// The exchange currency e.g USDT of the bot service. Not the pair symbol.
		/// </summary>
		public string ExCurrency { get; set; }

		/// <summary>
		/// The exchange on which the bot service is running.
		/// </summary>
		public ExchangeEnum Exchange { get; set; } = ExchangeEnum.Binance;

		/// <summary>
		/// Params for the strategy that the bot service is using. 
		/// </summary>
		public Dictionary<string, dynamic> StrategyParams { get; set; } = new Dictionary<string, dynamic>();

		/// <summary>
		/// Represents a collection of candle series, where each key is a string identifier
		/// (e.g., an interval like "15m") and the value is an array of <see cref="Candle"/> objects.
		/// This data is used by the bot's strategy for analysis.
		/// </summary>
		public Dictionary<string, Candle[]> CandleSeries { get; set; } = new();
		/// <summary>
		/// Gets or sets an action that initializes the bot service configuration.
		/// This action typically sets up initial states, loads data, or performs pre-computation.
		/// </summary>
		/// <remarks>The action takes the current <see cref="BotServiceConfig"/> instance as its parameter.</remarks>
		public Action<BotServiceConfig> Init { get; set; }
		/// <summary>
		/// Gets or sets an action that performs the primary calculations or logic for the bot service.
		/// This action is typically invoked at a specific interval or when certain conditions are met
		/// to execute the bot's trading strategy.
		/// </summary>
		/// <remarks>The action takes the current <see cref="BotServiceConfig"/> instance as its parameter.</remarks>
		public Action<BotServiceConfig> CalculateBot { get; set; }
		/// <summary>
		/// Gets or sets an action that performs calculations for a single "tick" or incremental step
		/// within the bot service's operation. This is often used for backtesting or real-time simulation
		/// where data is processed sequentially.
		/// </summary>
		/// <remarks>The action takes the current <see cref="BotServiceConfig"/> instance as its parameter.</remarks>
		public Action<BotServiceConfig> CalculateTick { get; set; }

		/// <summary>
		/// Read only property that returns the pair symbol of the bot service.
		/// </summary>
		public string PairSymbol { get => $"{Symbol}{ExCurrency}"; }

		/// <summary>
		/// Actual result of the bot service.
		/// </summary>
		public BotServiceResult BotServiceResult { get; set; }

		/// <summary>
		/// Provides a centralized collection of string constants representing the names of strategy parameters.
		/// This helps in standardizing access to parameters within the <see cref="StrategyParams"/> dictionary.
		/// </summary>
		public static class StrategyParamNames
		{
			/// <summary>
			/// List of candle series intervals that the bot service is using.
			/// </summary>
			public static readonly string CandleSeriesIntervals = "CandleSeriesIntervals";
		}

		
		/// <summary>
		/// Index of the current candle for tick calcualtion in the candle series.
		/// </summary>
		public int CurrentIndex { get; set; } = 0;

	}
}

