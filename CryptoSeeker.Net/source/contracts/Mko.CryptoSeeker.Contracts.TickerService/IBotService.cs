using Mko.CryptoSeeker.DomainModel;

namespace Mko.Cryptoseeker.Contracts
{
	/// <summary>
	/// Defines the contract for a bot service responsible for managing and executing automated operations.
	/// This service provides an interface for initializing, configuring, and triggering the bot's core
	/// calculation and update cycles.
	/// </summary>
	public interface IBotService
	{
		/// <summary>
		/// Gets the current configuration settings for the bot service.
		/// This property provides access to the operational parameters and settings that
		/// govern the bot's behavior and execution.
		/// </summary>
		BotServiceConfig BotServiceConfig { get; }

		/// <summary>
		/// Initializes the bot service with the specified configuration.
		/// This method should be called once to set up the bot's operational parameters
		/// before it begins processing or calculations.
		/// </summary>
		/// <param name="botServiceConfig">The configuration settings to be applied to the bot service.</param>
		void Init(BotServiceConfig botServiceConfig);
		/// <summary>
		/// Executes the primary calculation or processing logic of the bot.
		/// This method typically triggers a complete cycle of the bot's main operation,
		/// such as strategy execution, data analysis, or decision-making.
		/// </summary>
		void CalculateBot();
		/// <summary>
		/// Performs a granular, time-based calculation or update for the bot.
		/// This method is intended for incremental updates or processing steps that
		/// occur frequently, often in response to a time-based tick or interval.
		/// </summary>
		void CalculateTick();
	}
}
