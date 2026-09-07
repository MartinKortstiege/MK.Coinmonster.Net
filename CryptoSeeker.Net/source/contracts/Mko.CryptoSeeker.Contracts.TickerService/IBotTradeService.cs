using Mko.CryptoSeeker.DomainModel;

namespace Mko.Cryptoseeker.Contracts
{
    /// <summary>
    /// Defines the contract for a service that manages trading bot functionalities,
    /// including backtesting and configuration loading.
    /// </summary>
    public interface IBotTradeService
    {
        /// <summary>
        /// Gets the trading symbol or pair that this service instance operates on.
        /// </summary>
        string Symbol { get;  }
        /// <summary>
        /// Gets or sets a list of trade records associated with the bot.
        /// </summary>
        List<Trade> Trades { get; set; }
        /// <summary>
        /// Gets or sets a list of assets or holdings managed by the bot.
        /// </summary>
        List<Asset> Assets { get; set; }
        

        /// <summary>
        /// Initiates an asynchronous backtest simulation for the trading bot.
        /// </summary>
        /// <returns>A <see cref="Task{TResult}"/> that represents the asynchronous operation,
        /// resolving to a <see cref="BackTestBot"/> object containing the results of the backtest.</returns>
        Task<BackTestBot> BackTest();

        /// <summary>
        /// Asynchronously loads configuration settings for the trading bot.
        /// </summary>
        /// <param name="botConfig">The <see cref="BotConfig"/> object containing the settings to be loaded.</param>
        /// <returns>A <see cref="Task{TResult}"/> that represents the asynchronous operation,
        /// resolving to <c>true</c> if the configuration was successfully loaded; otherwise, <c>false</c>.</returns>
        Task<bool> Load(BotConfig botConfig);
    }
}
