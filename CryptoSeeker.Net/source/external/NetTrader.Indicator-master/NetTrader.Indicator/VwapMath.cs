using System.Collections.Generic;

namespace NetTrader.Indicator
{
    /// <summary>
    /// Shared cumulative-VWAP math used by every "restart the accumulation at some anchor point" VWAP
    /// variant (PeriodicVwap, SwingAnchoredVwap, AllTimeHighAnchoredVwap) - each of those only differs in
    /// how it decides WHERE the anchor points fall; once it has that list of segment boundaries, filling in
    /// the VWAP values within each segment is identical.
    /// </summary>
    internal static class VwapMath
    {
        public static void FillSegment(List<Ohlc> ohlcList, List<double?> output, int segmentStart, int segmentEnd)
        {
            double cumulativePriceVolume = 0;
            double cumulativeVolume = 0;
            for (int i = segmentStart; i <= segmentEnd; i++)
            {
                var typicalPrice = (ohlcList[i].High + ohlcList[i].Low + ohlcList[i].Close) / 3;
                cumulativePriceVolume += typicalPrice * ohlcList[i].Volume;
                cumulativeVolume += ohlcList[i].Volume;
                output[i] = cumulativeVolume > 0 ? cumulativePriceVolume / cumulativeVolume : (double?)null;
            }
        }

        /// <summary>
        /// Fills VWAP values for a series of consecutive segments, each running from one anchor index up to
        /// (but not including) the next anchor index, with the last segment running to the end of the data.
        /// </summary>
        public static void FillSegments(List<Ohlc> ohlcList, List<double?> output, IReadOnlyList<int> anchorIndices)
        {
            for (int a = 0; a < anchorIndices.Count; a++)
            {
                var segmentStart = anchorIndices[a];
                var segmentEnd = a + 1 < anchorIndices.Count ? anchorIndices[a + 1] - 1 : ohlcList.Count - 1;
                FillSegment(ohlcList, output, segmentStart, segmentEnd);
            }
        }
    }
}
