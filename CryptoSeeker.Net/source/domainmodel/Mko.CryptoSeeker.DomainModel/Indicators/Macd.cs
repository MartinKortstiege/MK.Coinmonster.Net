using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel.Indicators
{
    /// <summary>
    /// Represents the values of the Moving Average Convergence Divergence (MACD) indicator.
    /// This class serves as a data transfer object or a model for MACD calculations,
    /// encapsulating the signal line, trend line, and histogram values at a specific point in time.
    /// </summary>
    public class Macd
    {
        /// <summary>
        /// Gets or sets the value of the MACD Signal Line.
        /// This is typically a 9-period Exponential Moving Average (EMA) of the MACD Trend Line.
        /// A null value indicates that the signal line value is not available or not applicable.
        /// </summary>
        public double? MacdSignal { get; set; }
        /// <summary>
        /// Gets or sets the value of the MACD Trend Line.
        /// This is the difference between two Exponential Moving Averages (EMAs) of closing prices,
        /// typically the 12-period EMA minus the 26-period EMA.
        /// A null value indicates that the trend line value is not available or not applicable.
        /// </summary>
        public double? MacdTrend { get; set; }
        /// <summary>
        /// Gets or sets the value of the MACD Histogram.
        /// This represents the difference between the MACD Trend Line and the MACD Signal Line.
        /// A null value indicates that the histogram value is not available or not applicable.
        /// </summary>
        public double? MacdHistogram { get; set; }
      

        /// <summary>
        /// Initializes a new instance of the <see cref="Macd"/> class with specified MACD indicator values.
        /// </summary>
        /// <param name="macdSignal">The value for the MACD Signal Line. Can be null if not available.</param>
        /// <param name="macdTrend">The value for the MACD Trend Line. Can be null if not available.</param>
        /// <param name="macdHistogram">The value for the MACD Histogram. Can be null if not available.</param>
        public Macd(double? macdSignal, double? macdTrend, double? macdHistogram)
        {
            MacdSignal = macdSignal;
            MacdTrend = macdTrend;
            MacdHistogram = macdHistogram;
        }

    }
}

