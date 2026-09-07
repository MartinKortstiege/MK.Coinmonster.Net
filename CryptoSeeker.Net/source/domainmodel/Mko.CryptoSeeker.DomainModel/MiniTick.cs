
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Extensions;
using System.Text.Json.Serialization;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Represents a compact summary of ticker information for a financial instrument over a specified period, typically 24 hours.
    /// This class provides essential price and volume data points for quick analysis.
    /// </summary>
    public class MiniTick : IMiniTick
    {
        /// <summary>
        /// Gets or sets the trading symbol of the financial instrument (e.g., 'BTCUSDT').
        /// </summary>
        public string Symbol { get; set; }

        /// <summary>
        /// Gets or sets the last traded price of the financial instrument.
        /// This is typically the closing price for the reported period.
        /// </summary>
        public decimal LastPrice { get; set; }

        /// <summary>
        /// Gets or sets the opening price of the financial instrument for the period.
        /// </summary>
        public decimal OpenPrice { get; set; }

        /// <summary>
        /// Gets or sets the highest price reached by the financial instrument during the period.
        /// </summary>
        public decimal HighPrice { get; set; }

        /// <summary>
        /// Gets or sets the lowest price reached by the financial instrument during the period.
        /// </summary>
        public decimal LowPrice { get; set; }

        /// <summary>
        /// Gets or sets the total traded base asset volume for the financial instrument during the period.
        /// </summary>
        public decimal Volume { get; set; }

        /// <summary>
        /// Gets or sets the total traded quote asset volume for the financial instrument during the period.
        /// This represents the volume in the quote currency.
        /// </summary>
        public decimal QuoteVolume { get; set; }
        /// <summary>
        /// Gets or sets the exchange where the mini-tick data originated.
        /// </summary>
        public ExchangeEnum Exchange { get ; set; }
        /// <summary>
        /// Gets or sets the timestamp indicating when this mini-tick data was generated or last updated.
        /// </summary>
        public DateTime Timestamp { get ; set ; }
    }
}

