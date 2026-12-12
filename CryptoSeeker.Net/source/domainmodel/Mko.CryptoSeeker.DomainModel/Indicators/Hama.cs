using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel.Indicators
{
    /// <summary>
    /// Represents a Heiken Ashi candle's data, including its open, close, high, low,
    /// and derived properties such as color and price delta.
    /// </summary>
    public class Hama
    {
        /// <summary>
        /// Gets or sets the opening price of the Heiken Ashi candle.
        /// </summary>
        public double? Open { get; set; }
        /// <summary>
        /// Gets or sets the closing price of the Heiken Ashi candle.
        /// </summary>
        public double? Close { get; set; }
        /// <summary>
        /// Gets or sets the highest price reached by the Heiken Ashi candle.
        /// </summary>
        public double? High { get; set; }
        /// <summary>
        /// Gets or sets the lowest price reached by the Heiken Ashi candle.
        /// </summary>
        public double? Low { get; set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="Hama"/> class with specified
        /// open, close, high, and low values for a Heiken Ashi candle.
        /// </summary>
        /// <param name="open">The opening price for the Heiken Ashi candle.</param>
        /// <param name="close">The closing price for the Heiken Ashi candle.</param>
        /// <param name="high">The highest price for the Heiken Ashi candle.</param>
        /// <param name="low">The lowest price for the Heiken Ashi candle.</param>
        public Hama(double? open, double? close, double? high, double? low)
        {
            Open = open;
            Close = close;
            High = high;
            Low = low;
        }

        /// <summary>
        /// Gets the color of the Heiken Ashi candle, determined by the relationship between its closing and opening prices.
        /// </summary>
        /// <returns>
        /// "Red" if the close price is less than the open price (indicating a bearish candle);
        /// otherwise, "Green" (indicating a bullish or neutral candle).
        /// </returns>
        public string Color {get => Close - Open < 0 ? "Red" : "Green";}

        /// <summary>
        /// Gets the price difference between the closing and opening prices of the Heiken Ashi candle.
        /// </summary>
        /// <returns>
        /// The result of `Close - Open`. Returns 0 if the <see cref="Close"/> value is null or if the <see cref="Open"/> value is zero.
        /// </returns>
        public double Delta { get => Close == null || Open == 0 ? 0:(Double)Close - (Double)Open; }

    }
}

