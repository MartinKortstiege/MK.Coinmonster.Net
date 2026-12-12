namespace CryptoManager.Net.Indicators
{
    /// <summary>
    /// Everything IndicatorMath/IndicatorChecks can compute for one (symbol, interval)'s currently cached
    /// candles, serialized as ONE JSON text column per (symbol, interval) row in IndicatorCache - not one
    /// column per indicator, and not one JSON object per candle. A column-of-arrays ("structure of arrays")
    /// shape rather than an array of per-candle objects is what actually makes this space-efficient: an
    /// array of objects would repeat every property name once per candle, while this repeats each name
    /// exactly once for the whole series. Matches the described read pattern directly - "give me all of a
    /// symbol's indicators" is a single-row read of the whole payload, no per-value SQL filtering
    /// ("WHERE Macd > x") is ever needed, so there's no reason to normalize this into per-indicator columns
    /// or rows.
    /// </summary>
    public class IndicatorCachePayload
    {
        public long[] OpenTimeUnix { get; set; } = [];

        public double?[] Dema20 { get; set; } = [];
        public double?[] Dema50 { get; set; } = [];
        public double?[] Rsi7 { get; set; } = [];
        public double?[] Rsi14 { get; set; } = [];
        public double?[] MacdLine { get; set; } = [];
        public double?[] MacdSignal { get; set; } = [];
        public double?[] MacdHistogram { get; set; } = [];
        public double?[] HaOpen { get; set; } = [];
        public double?[] HaHigh { get; set; } = [];
        public double?[] HaLow { get; set; } = [];
        public double?[] HaClose { get; set; } = [];

        public double?[] VwapDay { get; set; } = [];
        public double?[] VwapWeek { get; set; } = [];
        public double?[] VwapMonth { get; set; } = [];
        public double?[] VwapAllTimeHigh { get; set; } = [];
        public double?[] VwapSwingHigh { get; set; } = [];
        public double?[] VwapSwingLow { get; set; } = [];

        /// <summary>DCA-20: point of control of the previous UTC day/week at each candle (from 1h candles).</summary>
        public double?[] PocDay { get; set; } = [];
        public double?[] PocWeek { get; set; } = [];

        public int[] CheckRsiRange { get; set; } = [];
        public int[] CheckMacdTrendLast10 { get; set; } = [];
        public int[] CheckMacdTrendChangeDirection { get; set; } = [];
        public int[] CheckMacdHistTrendLast10 { get; set; } = [];
    }
}
