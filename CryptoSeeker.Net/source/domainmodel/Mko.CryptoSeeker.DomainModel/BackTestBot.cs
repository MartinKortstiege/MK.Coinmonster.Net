using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Represents a back-testing bot simulation. This class is deprecated.
    /// </summary>
    public class BackTestBot
    {
        /// <summary>
        /// Gets or sets the configuration settings for the back-testing bot.
        /// </summary>
        public BotConfig BotConfig { get; set; }

        /// <summary>
        /// Gets or sets the collection of trades executed during the back-test.
        /// </summary>
        public Trade[] Trades { get; set; }
        /// <summary>
        /// Gets or sets the collection of assets managed or traded during the back-test.
        /// </summary>
        public Asset[] Assets { get; set; }

        /// <summary>
        /// Gets or sets the total net profit achieved during the back-test.
        /// </summary>
        public decimal Profit { get; set; }
        /// <summary>
        /// Gets or sets the total net profit expressed as a percentage of the initial capital during the back-test.
        /// </summary>
        public decimal ProfitPercent { get; set; }
        /// <summary>
        /// Gets or sets the average daily profit expressed as a percentage, calculated over the back-test period.
        /// </summary>
        public decimal ProfitPercentPerDay { get; set; }

        /// <summary>
        /// Gets the total number of transactions (trades) executed during the back-test.
        /// This is a read-only property derived from the <see cref="Trades"/> collection.
        /// </summary>
        public int Transactions  { get => Trades.Count(); }
        /// <summary>
        /// Gets the count of trades that resulted in a positive profit (Take Profit trades).
        /// This is a read-only property derived from the <see cref="Assets"/> collection.
        /// </summary>
        public int TpTradesCount { get => Assets.Count(x => x.ExchangeProfitTrade > 0 ); }
        /// <summary>
        /// Gets the count of trades that resulted in a negative profit (Stop Loss trades).
        /// This is a read-only property derived from the <see cref="Assets"/> collection.
        /// </summary>
        public int SlTradesCount { get => Assets.Count(x => x.ExchangeProfitTrade < 0); }

        /// <summary>
        /// Gets or sets an integer representing the number of data lines processed during the back-test,
        /// or a similar metric related to test progress/volume.
        /// </summary>
        public int Lines { get; set; }


    }
}

