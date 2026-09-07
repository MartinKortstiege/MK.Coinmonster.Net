using Mko.Cryptoseeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.DomainModel.Indicators;
using Mko.CryptoSeeker.Extensions;
using System.Linq;
using System.Reflection.Metadata.Ecma335;

/// <summary>
/// Provides functionality to perform various checks and calculations related to the MACD (Moving Average Convergence Divergence) indicator
/// on a given set of candle data. This class implements the <see cref="IChecks"/> interface
/// to integrate with a broader checking framework.
/// </summary>
/// <remarks>
/// The checks performed include analyzing MACD trend over a specified period,
/// identifying changes in MACD trend direction, and evaluating MACD Histogram trends.
/// </remarks>
namespace Mko.CryptoSeeker.Services.TickerService
{
    public class ChecksMacd : IChecks
    {
        private Candle[] data;
        private CheckResultEntries[] results;

        /// <summary>
        /// Initiates the MACD-related checks and calculations on the previously loaded candle data.
        /// </summary>
        /// <returns>
        /// An array of <see cref="CheckResultEntries"/>, where each entry corresponds to a candle
        /// and contains the results of the performed MACD checks. Returns null if no MACD indicator
        /// values are found in the loaded data.
        /// </returns>
        public CheckResultEntries[] Calculate()
        {
            return Check();
        }

        /// <summary>
        /// Loads the candle data into the checker for subsequent analysis.
        /// This method must be called before <see cref="Calculate"/> to provide data for processing.
        /// </summary>
        /// <param name="data">An array of <see cref="Candle"/> objects representing the time series data
        /// on which MACD checks will be performed.</param>
        public void Load(Candle[] data)
        {
            this.data = data;
            results = new CheckResultEntries[data.Length];
        }

        private CheckResultEntries[] Check()
        {
            var startindex = FindFirstIndicatorValue(IndicatorTypeEnum.MACD_12_26_9);
            if (startindex == -1) { return null; }

            var gradients = new Dictionary<int, double>();
            var histGradients = new Dictionary<int, double>();
            var macds = new Dictionary<int, double>();
            var macdsHist = new Dictionary<int, double>();
            var macdHistSumAbs = 0.0;
            var macdHistCount = 0;
            var macdHistAvg = 0.0;
            for (int i = startindex + 1; i < data.Length; i++)
            {
                gradients.Add(i, (double)(data[i].GetValue<Macd?>(IndicatorTypeEnum.MACD_12_26_9).MacdTrend - data[i - 1].GetValue<Macd?>(IndicatorTypeEnum.MACD_12_26_9).MacdTrend));
                macds.Add(i, (double)data[i].GetValue<Macd?>(IndicatorTypeEnum.MACD_12_26_9).MacdTrend);
                var macdHist = data[i].GetValue<Macd?>(IndicatorTypeEnum.MACD_12_26_9).MacdHistogram;
                var macdHistPrevios = data[i - 1].GetValue<Macd?>(IndicatorTypeEnum.MACD_12_26_9).MacdHistogram;
                if (macdHist != null && macdHistPrevios != null)
                {
                    histGradients.Add(i, (double)macdHist - (double)macdHistPrevios);
                    macdHistSumAbs += Math.Abs((double)(macdHist));
                    macdHistCount++;
                    macdsHist.Add(i, (double)(macdHist));
                }

            }
            macdHistAvg = macdHistSumAbs / (double)macdHistCount;

            for (int i = startindex + 11; i < data.Length; i++)
            {
                var countPositivGradient = 0;
                var minPos = 0;
                var maxPos = 0;
                double minVal = double.MaxValue;
                double maxVal = double.MinValue;
                for (int n = i - 10; n <= i; n++)
                {
                    if (gradients[n] > 0) { countPositivGradient++; }
                    if (macds[n] > maxVal) { maxVal = macds[n]; maxPos = n; }
                    if (macds[n] < minVal) { minVal = macds[n]; minPos = n; }
                }
                int result = 0;
                // MacdTrendLast10Candles
                try
                {
                    if (minPos < maxPos && countPositivGradient > 5 && maxVal <= macds[i]) { result = 1; }
                    if (maxPos < minPos && countPositivGradient < 5 && minVal >= macds[i]) { result = -1; }
                    if (results[i] == null) { results[i] = new(); }

                    results[i].Checks.UpsertValue(CheckEnum.MacdTrendLast10Candles, result);

                }
                catch (Exception)
                {
                    results[i].Checks.UpsertValue(CheckEnum.MacdTrendLast10Candles, -99);

                }

                // MacdTrendChangeDirection

                try
                {
                    result = 0;
                    int gPositiv = 0;
                    int gNegativ = 0;

                    for (int n = i; n >= (i - 10); n--)
                    {
                        var grad = gradients[n];
                        if (grad == null) { continue; }
                        if (gNegativ > 0 && gradients[n] > 0)
                        {
                            result = -1;
                            n = i - 11;
                        }
                        if (gPositiv > 0 && gradients[n] < 0)
                        {
                            result = 1;
                            n = i - 11;
                        }
                        else
                        {
                            if (gradients[n] > 0) { gPositiv++; }
                            if (gradients[n] < 0) { gNegativ++; }
                        }

                    }
                    results[i].Checks.UpsertValue(CheckEnum.MacdTrendChangeDirection, result);
                }
                catch (Exception ex)
                {
                    results[i].Checks.UpsertValue(CheckEnum.MacdTrendChangeDirection, -99);

                }


                //MacdHistogram
                result = 0;
                int hPositiv = 0;
                int hNegativ = 0;
                int ii = 0;
                try
                {
                    for (int n = i; n >= (i - 10); n--)
                    {
                        ii = i;
                        double grad;
                        if (!histGradients.TryGetValue(n, out grad))
                        {
                            continue; ;
                        }

                        if (grad == null) {; }
                        if (hNegativ > 0 && histGradients[n] > 0)
                        {
                            result = -1;
                            n = i - 11;

                        }
                        if (hPositiv > 0 && histGradients[n] < 0)
                        {
                            result = 1;
                            n = i - 11;

                        }
                        if (hPositiv == 0 && hNegativ == 0)
                        {
                            if (histGradients[n] > 0) { hPositiv++; }
                            if (histGradients[n] < 0) { hNegativ++; }
                        }



                    }
                    results[i].Checks.UpsertValue(CheckEnum.MacdHistTrendLast10Candles, result);
                }
                catch (Exception ex)
                {
                    results[i].Checks.UpsertValue(CheckEnum.MacdHistTrendLast10Candles, -99);

                }

            }


            return results;
        }

        private int FindFirstIndicatorValue(IndicatorTypeEnum mACD_Trend)
        {
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i].GetValue<Macd?>(IndicatorTypeEnum.MACD_12_26_9).MacdTrend != null)
                {
                    return i;
                }
            }
            return -1;
        }
    }
}
