using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Represents a model for a back-tested grid trading bot.
    /// This class stores the results and state of a simulated grid trading strategy.
    /// </summary>
    /// <remarks>
    /// This class is marked as deprecated, indicating it may be superseded by newer implementations or is no longer actively maintained.
    /// </remarks>
    public class BackTestGridBot
    {
        /// <summary>
        /// Gets or sets the collection of order lines that define the grid strategy.
        /// Each order line represents a specific price level for placing buy or sell orders.
        /// </summary>
        public OrderLine[] Orderlines { get; set; }
        /// <summary>
        /// Gets or sets the collection of orders executed during the back-test.
        /// These are the individual buy or sell orders placed by the bot.
        /// </summary>
        public Order[] Orders { get; set; }
        /// <summary>
        /// Gets or sets the index of the currently active order line in the grid.
        /// This indicates the current position within the grid strategy.
        /// </summary>
        public int CurrentLine { get; set; }

        /// <summary>
        /// Gets or sets the collection of trades executed during the back-test.
        /// Each trade represents a completed buy and sell transaction.
        /// </summary>
        public Trade[] Trades { get; set; }
        /// <summary>
        /// Gets or sets the collection of assets managed by the bot during the back-test.
        /// This typically includes the base and quote currencies.
        /// </summary>
        public Asset[] Assets { get; set; }

        /// <summary>
        /// Gets or sets the total profit achieved during the back-test.
        /// This value is typically expressed in the quote currency.
        /// </summary>
        public decimal Profit { get; set; }
        /// <summary>
        /// Gets or sets the total profit achieved during the back-test, expressed as a percentage.
        /// This is calculated relative to the initial capital or a specified base.
        /// </summary>
        public decimal ProfitPercent { get; set; }
        /// <summary>
        /// Gets or sets the annualized profit percentage.
        /// This metric normalizes the profit over the duration of the back-test to a daily rate.
        /// </summary>
        public decimal ProfitPercentPerDay { get; set; }

        /// <summary>
        /// Gets or sets the total number of transactions (buy or sell operations) performed during the back-test.
        /// </summary>
        public int Transactions  { get; set; }

        /// <summary>
        /// Gets or sets the total number of grid lines defined for the strategy.
        /// This represents the depth or resolution of the trading grid.
        /// </summary>
        public int Lines { get; set; }


    }
}

