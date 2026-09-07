using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Extensions;

namespace Mko.CryptoSeeker.Services.TickerService
{
    /// <summary>
    /// Implements the <see cref="IChecks"/> interface to perform Relative Strength Index (RSI) specific checks on candle data.
    /// This class evaluates RSI values against predefined thresholds to determine the strength of price movements,
    /// indicating potential overbought or oversold conditions based on the RSI value.
    /// </summary>
    public class ChecksRsi : IChecks
    {
        private Candle[] data;
        private CheckResultEntries[] results;

        /// <summary>
        /// Calculates the RSI check results based on the previously loaded candle data.
        /// This method processes each candle's RSI value and assigns a numerical indicator
        /// (1 for bullish/positive, -1 for bearish/negative, 0 for neutral) based on
        /// whether the RSI falls into specific ranges (e.g., overbought, oversold, or middle range).
        /// </summary>
        /// <returns>An array of <see cref="CheckResultEntries"/> containing the RSI check outcomes for each candle.</returns>
        /// <exception cref="System.Exception">
        /// Thrown if an unexpected error occurs during the calculation process, for instance,
        /// if the internal data structures are not properly initialized or accessed.
        /// </exception>
        public CheckResultEntries[] Calculate()
        {
            return CheckRsi();
        }

        /// <summary>
        /// Loads the candle data into the checker for subsequent RSI analysis.
        /// This method initializes the internal data store and prepares the results array.
        /// It must be called before <see cref="Calculate"/> to provide the necessary input data for analysis.
        /// </summary>
        /// <param name="data">An array of <see cref="Candle"/> objects representing historical price data,
        /// from which RSI values will be extracted and evaluated.</param>
        public void Load(Candle[] data)
        {
            this.data = data;
            results = new CheckResultEntries[data.Length];
        }

        private CheckResultEntries[] CheckRsi()
        {
            try
            {

                for (int i = 0; i < data.Length; i++)
                {

                    int result = 0;
                    var rsi14 = data[i].GetValue<double?>(IndicatorTypeEnum.RSI_14);
                    if (rsi14 == null && results[i]?.Checks != null  )
                    {
                        if (results[i].Checks.ContainsKey(CheckEnum.RsiValueInRange)){ results[i].Checks.Remove(CheckEnum.RsiValueInRange); }
                        continue;
                    }
                    if (results[i] == null) { results[i] = new(); }

                    if (rsi14 >= 55 & rsi14 <= 65) { result = 1; }
                    if (rsi14 >= 30 & rsi14 <= 45) { result = -1; }
                    if (rsi14 < 30) { result = 1; }
                    if (rsi14 > 70) { result = -1; }
                    results[i].Checks.UpsertValue(CheckEnum.RsiValueInRange, result);

                }
            }
            catch (Exception)
            {

                throw;
            }

            return results;







        }
    }
}
