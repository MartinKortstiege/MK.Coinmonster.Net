using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Represents the configuration settings for a trading bot.
    /// This class encapsulates various parameters that define how a bot operates,
    /// including its status, direction, closing conditions, and financial metrics.
    /// </summary>
    public class BotConfig
    {
        /// <summary>
        /// Defines the types of closing conditions for a trading bot's position.
        /// </summary>
        public enum BotCloseTypeEnum
        {
            /// <summary>
            /// No specific close type defined or applicable.
            /// </summary>
            None = 0,
            /// <summary>
            /// The position is closed based on a predefined stop-loss price.
            /// </summary>
            StopLoss = 1,
            /// <summary>
            /// The position is closed based on a predefined take-profit price.
            /// </summary>
            TakeProfit  = 2,
            /// <summary>
            /// The position is closed by placing a limit order.
            /// </summary>
            LimitOrder = 3,
            /// <summary>
            /// The position is closed immediately at the current market price.
            /// </summary>
            MarketPrice = 4,
        }

        /// <summary>
        /// Defines the possible operational statuses of a trading bot.
        /// </summary>
        public enum BotStatusEnum
        {
            /// <summary>
            /// No specific status defined or the initial state.
            /// </summary>
            None = 0,
            /// <summary>
            /// The bot is in a checking phase, potentially validating conditions or data.
            /// </summary>
            Check = 1,
            /// <summary>
            /// The bot is actively running and executing its strategy.
            /// </summary>
            Running = 2,
            /// <summary>
            /// The bot has completed its operation, either successfully or due to a defined termination condition.
            /// </summary>
            Ended = 3,
        }

        /// <summary>
        /// Defines the trading direction or type of operation for a bot.
        /// </summary>
        public enum BotDirectionEnum
        {
            /// <summary>
            /// No specific direction defined.
            /// </summary>
            None = 0,
            /// <summary>
            /// The bot is configured for buying operations (long positions).
            /// </summary>
            Buy = 1,
            /// <summary>
            /// The bot is configured for selling operations (short positions).
            /// </summary>
            Sell = 2,
            /// <summary>
            /// The bot can execute both buying and selling operations (e.g., hedging or market making).
            /// </summary>
            Mixed = 3,
        }

        
        /// <summary>
        /// Gets or sets the date and time when the bot last performed a check or validation.
        /// </summary>
        public DateTime CheckDate { get; set; }
        /// <summary>
        /// Gets or sets the date and time when the bot's operation officially started.
        /// </summary>
        public DateTime StartDate { get; set; }
        /// <summary>
        /// Gets or sets the date and time when the bot's operation officially ended.
        /// </summary>
        public DateTime EndDate { get; set; }
        /// <summary>
        /// Gets or sets the initial price at which the bot's position was opened or evaluated.
        /// </summary>
        public double StartPrice { get; set; }
        /// <summary>
        /// Gets or sets the price level at which a stop-loss order would be triggered to close the position.
        /// </summary>
        public double StopLossPrice { get; set; }
        /// <summary>
        /// Gets or sets the total amount of the exchange currency involved in the bot's operations.
        /// </summary>
        public double ExAmount { get; set; }
        /// <summary>
        /// Gets or sets the symbol of the exchange currency (e.g., "USD", "BTC").
        /// </summary>
        public string ExCurrency { get; set; }


        /// <summary>
        /// Gets or sets the type of closing condition to be applied to the bot's position.
        /// </summary>
        public BotCloseTypeEnum CloseType { get; set;}
        /// <summary>
        /// Gets or sets the primary trading direction (Buy, Sell, or Mixed) for the bot.
        /// </summary>
        public BotDirectionEnum Direction { get; set; }
        /// <summary>
        /// Gets or sets the current operational status of the bot.
        /// </summary>
        public BotStatusEnum BotStatus { get; set; }
        /// <summary>
        /// Gets or sets the base currency symbol (e.g., "ETH", "AAPL") for the trading pair.
        /// </summary>
        public string Symbol { get; set; }
        /// <summary>
        /// Gets the combined trading pair symbol, formed by concatenating the <see cref="Symbol"/> and <see cref="ExCurrency"/>.
        /// For example, if Symbol is "BTC" and ExCurrency is "USD", PairSymbol will be "BTCUSD".
        /// </summary>
        public string PairSymbol { get => $"{Symbol}{ExCurrency}"; }
        /// <summary>
        /// Gets or sets the maximum acceptable percentage drawdown from a peak value before the bot takes action or exits.
        /// </summary>
        public double MaxDrawDownPercent { get; set; }
        /// <summary>
        /// Gets or sets the percentage threshold relative to the entry price at which the bot aims to move the stop-loss to the break-even point.
        /// </summary>
        public double BreakEvenPercent { get; set; }
        /// <summary>
        /// Gets or sets the percentage delta for trailing stop-loss or take-profit mechanisms.
        /// This value defines how far the trailing price trails the current market price.
        /// </summary>
        public double TralingDeltaPercent { get; set; }



    }
}

