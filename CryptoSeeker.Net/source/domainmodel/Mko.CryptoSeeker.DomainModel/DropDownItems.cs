using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Extensions;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Provides static collections of predefined items suitable for populating UI dropdown lists.
    /// This class serves as a central repository for commonly used options like time intervals and indicator types.
    /// </summary>
    public static class DropDownItems
    {
        /// <summary>
        /// Gets a static list of predefined time span strings.
        /// These strings represent various time intervals commonly used in financial charts or data aggregation.
        /// </summary>
        /// <value>A read-only list of time span strings (e.g., "1m", "5m", "1h", "1d").</value>
        public static List<string> TimeSpans { get; } = new List<string> { "1m", "5m", "15m", "30m", TimeIntervals.Hour, "4h", "1d" };
        /// <summary>
        /// Gets a static list of predefined candle indicator types.
        /// These types are used to specify different methodologies for candlestick aggregation or display.
        /// </summary>
        /// <value>A read-only list of <see cref="IndicatorTypeEnum"/> values.</value>
        public static List<IndicatorTypeEnum> CandleTypes { get; } = new List<IndicatorTypeEnum> { IndicatorTypeEnum.None, IndicatorTypeEnum.HAMA_20, IndicatorTypeEnum.HAMA_5, IndicatorTypeEnum.HAMA };
    }
}

