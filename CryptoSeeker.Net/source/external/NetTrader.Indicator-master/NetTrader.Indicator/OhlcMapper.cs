using System.Collections.Generic;
using System.Linq;
using Mko.CryptoSeeker.DomainModel;

namespace NetTrader.Indicator
{
    /// <summary>
    /// The Candle[] -&gt; List&lt;Ohlc&gt; conversion IndicatorCalculatorBase.Load(Candle[]) has always done
    /// inline, pulled out so callers that need to feed the SAME candle array into many indicator instances
    /// (SymbolDataService.GetSymbolPriceAsync does this ~15+ times per call) can build it once and reuse it
    /// via Load(List&lt;Ohlc&gt;) instead of paying for the mapping + OrderBy sort on every single instance.
    /// Safe to share the same instance across indicators because Load(List&lt;Ohlc&gt;) clones it (see
    /// Utils.DeepClone) before an indicator gets a chance to mutate its own copy in place.
    /// </summary>
    public static class OhlcMapper
    {
        public static List<Ohlc> FromCandles(Candle[] candles)
        {
            return candles.Select(x => new Ohlc
            {
                AdjClose = (double)x.ClosePrice,
                High = (double)x.HighPrice,
                Low = (double)x.LowPrice,
                Open = (double)x.OpenPrice,
                Date = x.OpenTime,
                Volume = (double)x.Volume,
                Close = (double)x.ClosePrice,
            }).OrderBy(x => x.Date).ToList();
        }
    }
}
