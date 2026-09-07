namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Represents the aggregated result of a specific cryptographic indicator check or analysis.
    /// This class stores various metrics such as the type of indicator, the name of the check,
    /// and the counts for bullish, bearish, and neutral outcomes.
    /// </summary>
    public class CheckResult
    {
        /// <summary>
        /// Gets or sets the type of the cryptographic indicator or analysis performed.
        /// This string identifies the category or nature of the indicator, e.g., "MovingAverage", "RSI", "MACD".
        /// </summary>
        public string IndicatorType { get; set; }
        /// <summary>
        /// Gets or sets the specific name of the check or analysis conducted.
        /// This provides a more granular identifier for the exact check within an indicator type,
        /// e.g., "50-Day SMA Cross", "RSI Overbought", "MACD Divergence".
        /// </summary>
        public string CheckName { get; set; }

        /// <summary>
        /// Gets or sets the count or score representing a bearish outcome for the analysis.
        /// A higher value indicates a stronger bearish signal or more bearish observations.
        /// Defaults to 0.
        /// </summary>
        public int Bear { get; set; } = 0;
        /// <summary>
        /// Gets or sets the count or score representing a bullish outcome for the analysis.
        /// A higher value indicates a stronger bullish signal or more bullish observations.
        /// Defaults to 0.
        /// </summary>
        public int Bull { get; set; } = 0;
        /// <summary>
        /// Gets or sets the count or score representing a neutral outcome for the analysis.
        /// This value indicates observations that are neither clearly bullish nor bearish.
        /// Defaults to 0.
        /// </summary>
        public int Neutral { get; set; } = 0;
    }
}

