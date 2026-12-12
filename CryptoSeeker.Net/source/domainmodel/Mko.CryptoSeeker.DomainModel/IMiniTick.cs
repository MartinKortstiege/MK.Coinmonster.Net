/// <summary>
/// Represents a simplified snapshot of a financial instrument's market data, often referred to as a "mini tick".
/// This interface provides essential pricing, volume, and identification details for a specific trading pair
/// on a given exchange at a particular timestamp.
/// </summary>
using Mko.CryptoSeeker.DomainModel.Enums;

namespace Mko.CryptoSeeker.DomainModel
{
    public interface IMiniTick
    {
        /// <summary>
        /// Gets or sets the highest price recorded for the instrument within the reporting period of this tick.
        /// </summary>
        decimal HighPrice { get; set; }
        /// <summary>
        /// Gets or sets the price of the last trade executed for the instrument.
        /// </summary>
        decimal LastPrice { get; set; }
        /// <summary>
        /// Gets or sets the lowest price recorded for the instrument within the reporting period of this tick.
        /// </summary>
        decimal LowPrice { get; set; }
        /// <summary>
        /// Gets or sets the price of the first trade executed for the instrument at the beginning of the reporting period.
        /// </summary>
        decimal OpenPrice { get; set; }
        /// <summary>
        /// Gets or sets the cumulative volume of trades in the quote currency (e.g., USD, USDT) during the reporting period.
        /// </summary>
        decimal QuoteVolume { get; set; }
        /// <summary>
        /// Gets or sets the trading pair symbol (e.g., "BTCUSDT", "ETHUSD") to which this tick data applies.
        /// </summary>
        string Symbol { get; set; }
        /// <summary>
        /// Gets or sets the cumulative volume of trades in the base currency (e.g., BTC, ETH) during the reporting period.
        /// </summary>
        decimal Volume { get; set; }
        /// <summary>
        /// Gets or sets the exchange from which this mini tick data originated.
        /// </summary>
        ExchangeEnum Exchange { get; set; }
        /// <summary>
        /// Gets or sets the timestamp indicating when this tick data was recorded or last updated.
        /// </summary>
        DateTime Timestamp { get; set; }
    }
}
