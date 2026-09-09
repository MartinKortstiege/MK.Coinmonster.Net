using System.Collections.Generic;

namespace NetTrader.Indicator
{
    /// <summary>
    /// VWAP re-anchored every time a new high is made within the currently loaded candle window. This is NOT
    /// a true, whole-history all-time-high - Load(Candle[]) only ever sees whatever date range the caller
    /// requested, so "all-time" here means "highest point reached so far within that window". The anchor
    /// keeps jumping forward to each fresh high as one is made; if price never exceeds the first candle's
    /// high, the whole series stays anchored at index 0.
    /// </summary>
    public class AllTimeHighAnchoredVwap : IndicatorCalculatorBase<SingleDoubleSerie>
    {
        protected override List<Ohlc> OhlcList { get; set; }

        public override SingleDoubleSerie Calculate()
        {
            var serie = new SingleDoubleSerie();
            if (OhlcList.Count == 0)
            {
                return serie;
            }

            var anchorIndices = new List<int> { 0 };
            var runningHigh = OhlcList[0].High;
            for (int i = 1; i < OhlcList.Count; i++)
            {
                if (OhlcList[i].High > runningHigh)
                {
                    runningHigh = OhlcList[i].High;
                    anchorIndices.Add(i);
                }
            }

            for (int i = 0; i < OhlcList.Count; i++)
            {
                serie.Values.Add(null);
            }

            for (int a = 0; a < anchorIndices.Count; a++)
            {
                var segmentStart = anchorIndices[a];
                var segmentEnd = a + 1 < anchorIndices.Count ? anchorIndices[a + 1] - 1 : OhlcList.Count - 1;

                double cumulativePriceVolume = 0;
                double cumulativeVolume = 0;
                for (int i = segmentStart; i <= segmentEnd; i++)
                {
                    var typicalPrice = (OhlcList[i].High + OhlcList[i].Low + OhlcList[i].Close) / 3;
                    cumulativePriceVolume += typicalPrice * OhlcList[i].Volume;
                    cumulativeVolume += OhlcList[i].Volume;
                    serie.Values[i] = cumulativeVolume > 0 ? cumulativePriceVolume / cumulativeVolume : (double?)null;
                }
            }

            return serie;
        }
    }
}
