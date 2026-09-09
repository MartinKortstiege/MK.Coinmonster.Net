using System;
using System.Collections.Generic;
using System.Linq;

namespace NetTrader.Indicator
{
    /// <summary>
    /// Two VWAP series, each re-anchored every time a new *significant* zigzag swing high/low is confirmed.
    /// "Significant" is deliberately threshold-gated (minSwingPercent) rather than using every single-candle
    /// direction change, since a plain zigzag with no minimum size would treat almost every candle as a fresh
    /// pivot and make "last swing high/low" meaningless noise.
    /// </summary>
    /// <remarks>
    /// A pivot is only confirmed once price has since moved at least minSwingPercent away from it in the
    /// opposite direction - so, like any zigzag, this is necessarily a hindsight computation: candle k isn't
    /// known to be a pivot until some later candle k+m confirms it. This method computes the whole series in
    /// one batch pass with full knowledge of later data, so values from k onward correctly show VWAP anchored
    /// at k as soon as k is confirmed - this is standard behavior for a historical/charting indicator (the
    /// same way TradingView's built-in pivot-anchored VWAP works), not a live/streaming signal.
    /// </remarks>
    public class SwingAnchoredVwap : IndicatorCalculatorBase<SwingAnchoredVwapSerie>
    {
        protected override List<Ohlc> OhlcList { get; set; }
        private readonly double _minSwingPercent;

        public SwingAnchoredVwap(double minSwingPercent = 2.0)
        {
            _minSwingPercent = minSwingPercent;
        }

        public override SwingAnchoredVwapSerie Calculate()
        {
            var serie = new SwingAnchoredVwapSerie();
            for (int i = 0; i < OhlcList.Count; i++)
            {
                serie.FromLastSwingHigh.Add(null);
                serie.FromLastSwingLow.Add(null);
            }

            if (OhlcList.Count == 0)
            {
                return serie;
            }

            var pivots = FindPivots();
            FillAnchoredVwap(serie.FromLastSwingHigh, pivots.Where(p => p.IsHigh).Select(p => p.Index).ToList());
            FillAnchoredVwap(serie.FromLastSwingLow, pivots.Where(p => !p.IsHigh).Select(p => p.Index).ToList());
            return serie;
        }

        private List<(int Index, bool IsHigh)> FindPivots()
        {
            var pivots = new List<(int Index, bool IsHigh)>();
            var direction = 0; // 0 = not yet determined, 1 = tracking a candidate high, -1 = tracking a candidate low
            var extremeIndex = 0;
            var extremeHigh = OhlcList[0].High;
            var extremeLow = OhlcList[0].Low;

            for (int i = 1; i < OhlcList.Count; i++)
            {
                if (direction >= 0)
                {
                    if (OhlcList[i].High >= extremeHigh)
                    {
                        extremeHigh = OhlcList[i].High;
                        extremeIndex = i;
                        direction = 1;
                        continue;
                    }
                    if (extremeHigh > 0 && OhlcList[i].Low <= extremeHigh * (1 - _minSwingPercent / 100))
                    {
                        pivots.Add((extremeIndex, true));
                        direction = -1;
                        extremeLow = OhlcList[i].Low;
                        extremeIndex = i;
                        continue;
                    }
                }

                if (direction <= 0)
                {
                    if (OhlcList[i].Low <= extremeLow)
                    {
                        extremeLow = OhlcList[i].Low;
                        extremeIndex = i;
                        direction = -1;
                        continue;
                    }
                    if (extremeLow > 0 && OhlcList[i].High >= extremeLow * (1 + _minSwingPercent / 100))
                    {
                        pivots.Add((extremeIndex, false));
                        direction = 1;
                        extremeHigh = OhlcList[i].High;
                        extremeIndex = i;
                    }
                }
            }

            return pivots;
        }

        /// <summary>
        /// Splits the series into segments starting at each pivot index (running to just before the next
        /// pivot of the same type, or to the end of the data for the last one), computing a fresh cumulative
        /// VWAP within each segment. Candles before the first pivot are left null - there's no confirmed
        /// anchor yet.
        /// </summary>
        private void FillAnchoredVwap(List<double?> output, List<int> pivotIndices)
        {
            for (int p = 0; p < pivotIndices.Count; p++)
            {
                var segmentStart = pivotIndices[p];
                var segmentEnd = p + 1 < pivotIndices.Count ? pivotIndices[p + 1] - 1 : OhlcList.Count - 1;

                double cumulativePriceVolume = 0;
                double cumulativeVolume = 0;
                for (int i = segmentStart; i <= segmentEnd; i++)
                {
                    var typicalPrice = (OhlcList[i].High + OhlcList[i].Low + OhlcList[i].Close) / 3;
                    cumulativePriceVolume += typicalPrice * OhlcList[i].Volume;
                    cumulativeVolume += OhlcList[i].Volume;
                    output[i] = cumulativeVolume > 0 ? cumulativePriceVolume / cumulativeVolume : (double?)null;
                }
            }
        }
    }
}
