using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel.Indicators
{
    /// <summary>
    /// Represents the calculated components of a Bollinger Band indicator.
    /// This class encapsulates the various values (lower, middle, upper bands, bandwidth, and %B)
    /// at a specific point in time, providing a comprehensive view of this technical analysis tool.
    /// </summary>
    public class BollingerBand
    {
        /// <summary>
        /// Gets or sets the value of the lower Bollinger Band.
        /// This band typically represents a lower standard deviation from the simple moving average.
        /// </summary>
        public double? LowerBand { get; set; }
        /// <summary>
        /// Gets or sets the value of the middle Bollinger Band.
        /// This band is typically a simple moving average of the price over a specified period.
        /// </summary>
        public double? MidBand { get; set; }
        /// <summary>
        /// Gets or sets the value of the upper Bollinger Band.
        /// This band typically represents an upper standard deviation from the simple moving average.
        /// </summary>
        public double? UpperBand { get; set; }
        /// <summary>
        /// Gets or sets the bandwidth of the Bollinger Bands.
        /// Bandwidth provides a normalized measure of volatility, calculated as (Upper Band - Lower Band) / Mid Band.
        /// </summary>
        public double? BandWidth { get; set; }
        /// <summary>
        /// Gets or sets the %B (percent B) value.
        /// %B measures a price's position relative to the bands, calculated as (Price - Lower Band) / (Upper Band - Lower Band).
        /// </summary>
        public double? BPercent { get; set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="BollingerBand"/> class with specified band values and related metrics.
        /// </summary>
        /// <param name="lowerBand">The value for the lower Bollinger Band.</param>
        /// <param name="midBand">The value for the middle Bollinger Band (typically the simple moving average).</param>
        /// <param name="upperBand">The value for the upper Bollinger Band.</param>
        /// <param name="bandWidth">The calculated bandwidth of the Bollinger Bands.</param>
        /// <param name="bPercent">The calculated %B value.</param>
        public BollingerBand(double? lowerBand, double? midBand, double? upperBand, double? bandWidth, double? bPercent)
        {
            LowerBand = lowerBand;
            MidBand = midBand;
            UpperBand = upperBand;
            BandWidth = bandWidth;
            BPercent = bPercent;
        }

    }
}

