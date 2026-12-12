using System.Collections.Generic;

namespace NetTrader.Indicator
{
    public static class Utils
    {
        /// <summary>
        /// Was previously a BinaryFormatter-based deep clone (BinaryFormatter is obsolete/removed in modern
        /// .NET), commented out and replaced with a bare "return (T)obj" - i.e. NOT a clone at all, just the
        /// same reference back. That went unnoticed because the only caller,
        /// IndicatorCalculatorBase.Load(List&lt;Ohlc&gt;), was itself never actually used anywhere with a
        /// shared source list (every real caller goes through Load(Candle[]), which builds a fresh List
        /// every time) - but it's a live footgun for anyone who DOES share one: several calculators (e.g.
        /// BollingerBand.Calculate) mutate their OhlcList's Close field in place, which would leak across
        /// every other calculator sharing the same (not actually cloned) instances.
        /// </summary>
        public static T DeepClone<T>(this T obj)
        {
            if (obj is List<Ohlc> ohlcList)
            {
                var clone = new List<Ohlc>(ohlcList.Count);
                foreach (var item in ohlcList)
                {
                    clone.Add(new Ohlc
                    {
                        Date = item.Date,
                        Open = item.Open,
                        High = item.High,
                        Low = item.Low,
                        Close = item.Close,
                        Volume = item.Volume,
                        AdjClose = item.AdjClose
                    });
                }
                return (T)(object)clone;
            }

            return obj;
        }
    }
}
