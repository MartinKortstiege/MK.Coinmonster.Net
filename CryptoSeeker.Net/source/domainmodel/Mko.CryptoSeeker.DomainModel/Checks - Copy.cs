using Mko.CryptoSeeker.DomainModel.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Represents a data range, typically used for time-series data or price ranges,
    /// encompassing various attributes like range type, time boundaries, and high/low values.
    /// </summary>
    public class Ranges
    {
        /// <summary>
        /// Gets or sets the type of the range, as defined by the <see cref="RangeType"/> enumeration.
        /// </summary>
        public RangeType RangeType { get; set; }

        /// <summary>
        /// Gets or sets the start date and time of the range.
        /// </summary>
        public DateTime OpenTime { get; set; }
        /// <summary>
        /// Gets or sets the end date and time of the range.
        /// </summary>
        public DateTime CloseTime { get; set; }

        /// <summary>
        /// Gets or sets the highest value recorded within this range.
        /// </summary>
        public double High { get; set; }
        /// <summary>
        /// Gets or sets the lowest value recorded within this range.
        /// </summary>
        public double Low { get; set; }



    }
}

