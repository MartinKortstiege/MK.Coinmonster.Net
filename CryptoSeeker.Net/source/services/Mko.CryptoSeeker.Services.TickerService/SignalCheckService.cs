using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Contracts;
using Mko.CryptoSeeker.DomainModel;
using NetTrader.Indicator;
using Mko.CryptoSeeker.DomainModel.Enums;

/// <summary>
/// Provides services for performing various signal checks on financial market data.
/// This service implements the <see cref="ISignalCheckService"/> interface to evaluate
/// trading signals based on technical analysis indicators from candle data.
/// </summary>
namespace Mko.CryptoSeeker.Services.TickerService
{
    public class SignalCheckService : ISignalCheckService
    {
        /// <summary>
        /// Asynchronously calculates a collection of signal check results based on the provided candle data.
        /// This method processes the historical candle information to identify potential trading signals.
        /// </summary>
        /// <param name="klines">An array of <see cref="Candle"/> objects representing historical price data.</param>
        /// <returns>
        /// A task that represents the asynchronous operation. The task result contains
        /// an <see cref="IEnumerable{T}"/> of <see cref="CheckResult"/> objects,
        /// detailing the outcomes of the various signal checks.
        /// </returns>
        public async Task<IEnumerable<CheckResult>> CalcChecks(Candle[] klines)
        {
            List<CheckResult> rsiChecks = CheckBotStart(klines, klines.Length - 11, 10);
            return rsiChecks;
        }

        /// <summary>
        /// Performs an initial set of checks, likely to determine conditions suitable for a trading bot's operation.
        /// This method currently returns an empty list but is designed to encapsulate logic
        /// for evaluating a subset of candle data based on specified start and length parameters.
        /// </summary>
        /// <param name="klines">An array of <see cref="Candle"/> objects representing historical price data.</param>
        /// <param name="start">The starting index in the <paramref name="klines"/> array from which to begin copying data.</param>
        /// <param name="length">The number of <see cref="Candle"/> objects to copy from the <paramref name="klines"/> array.</param>
        /// <returns>
        /// A <see cref="List{T}"/> of <see cref="CheckResult"/> objects. Currently, this method returns an empty list.
        /// In previous iterations, it may have aggregated results from other internal check methods like RSI or MACD.
        /// </returns>
        private List<CheckResult> CheckBotStart(Candle[] klines, int start, int length)
        {
            var lastTenKlines = new Candle[length];
            Array.Copy(klines, start, lastTenKlines, 0, length);



            ////var rsiChecks = CheckRsi(lastTenKlines);
            //var mcadChecks = CheckMacd(lastTenKlines);

            //rsiChecks.AddRange(mcadChecks);
            //return rsiChecks;
            return new();
        }



        //private List<CheckResult> CheckMacd(Kline[] klines)
        //{
        //    var r = new CheckResult();
        //    r.CheckName = "Trend last 10 candles";
        //    r.IndicatorType = "MACD";
        //    var bulls = 0;
        //    var bears = 0;
        //    var neutrals = 0;
        //    double[] deltas = new double[klines.Length];
        //    double[] gradientSignal = new double[klines.Length];
        //    double[] gradientLinie = new double[klines.Length];


        //    var value = klines[0].GetValue(IndicatorTypeEnum.MACD_Trend);
        //    var signal = klines[0].GetValue(IndicatorTypeEnum.MACD_Signal);
        //    var min = klines.Min(x => x.GetValue(IndicatorTypeEnum.MACD_Trend));
        //    var max = klines.Max(x => x.GetValue(IndicatorTypeEnum.MACD_Signal));
        //    var minPos = 0;
        //    var maxPos = 0;
        //    //deltas[0] = (double)klines[i].MACDSignal - (double)klines[i].MACDLine;
        //    for (int i = 1; i < klines.Length; i++)
        //    {
        //        var value1 = klines[i].GetValue(IndicatorTypeEnum.MACD_Trend);
        //        var signal1 = klines[i].GetValue(IndicatorTypeEnum.MACD_Signal);
        //        if (value != null && signal != null && value1 != null && signal1 != null)
        //        {
        //            if (value < value1) { bulls++; }
        //            if (value1 < value) { bears++; }
        //            if (value1 == min) { minPos = i; }
        //            if (value1 == max) { maxPos = i; }

        //            deltas[i] = value1 - signal1;
        //            gradientSignal[i] = signal1 - signal;
        //            gradientLinie[i] = value1 - value;
        //        }
        //        value = value1;
        //        signal = signal1;
        //    }


        //    r.Bull = bulls > bears && minPos < maxPos ? 1 : 0;
        //    r.Bear = bears > bulls && maxPos < minPos ? 1 : 0;
        //    r.Neutral = (max - min) / max < 0.01 ? 1 : 0;

        //    var rCrossBull = new CheckResult();
        //    rCrossBull.CheckName = "MACD crossing Signal from down";
        //    rCrossBull.IndicatorType = "MACD";
        //    var rPositivDeltaGradient = new CheckResult();
        //    rPositivDeltaGradient.CheckName = "MACD After crossing positiv delta gradient";
        //    rPositivDeltaGradient.IndicatorType = "MACD";

        //    var minDelta = deltas.Min();
        //    var maxDelta = deltas.Max();
        //    var minDeltaPos = -1;
        //    var maxDeltaPos = -1;
        //    var firstPositivDelta = -1;
        //    var anzPosDeltasAfterCrossing = 0;
        //    var anzDeltaGradintPositivAfterCrossing = 0;
        //    if (deltas[1] == minDelta) { minDeltaPos = 1; }
        //    if (deltas[1] == maxDelta) { maxDeltaPos = 1; }
        //    for (int i = 2; i < klines.Length; i++)
        //    {
        //        if (deltas[i] == minDelta) { minDeltaPos = i; }
        //        if (deltas[i] == maxDelta) { maxDeltaPos = i; }

        //    }
        //    for (int i = minDeltaPos; i <= maxDeltaPos; i++)
        //    {
        //        if (deltas[i] > 0 && firstPositivDelta > 0)
        //        {
        //            anzPosDeltasAfterCrossing++;
        //            if (deltas[i] > deltas[i - 1]) { anzDeltaGradintPositivAfterCrossing++; }
        //        }
        //        if (deltas[i] > 0 && firstPositivDelta == -1) { firstPositivDelta = i; }
        //    }

        //    if (firstPositivDelta > 0)
        //    {
        //        var l = deltas.Length - firstPositivDelta;
        //        if (l == anzPosDeltasAfterCrossing) { rCrossBull.Bull = 1; }
        //        if (anzDeltaGradintPositivAfterCrossing == anzPosDeltasAfterCrossing) { rPositivDeltaGradient.Bull = 1; }
        //    }

        //    return new List<CheckResult> { r, rCrossBull, rPositivDeltaGradient };
        //}


    }


}

