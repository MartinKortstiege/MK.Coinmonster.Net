namespace CoinMonsterMaui.Net.Indicators
{
    /// <summary>
    /// Ported from CryptoSeeker.Net's ChecksRsi.cs/ChecksMacd.cs (Mko.CryptoSeeker.Services.TickerService) -
    /// same thresholds/streak logic, rewritten against plain index-aligned arrays instead of a
    /// Candle[]/Dictionary&lt;int,double&gt; model. The MACD streak checks (MacdTrendChangeDirection,
    /// MacdHistTrendLast10Candles) originally used running counters that could climb past 1 without ever
    /// being reset, but were only ever compared as "&gt; 0" (a boolean "have we seen this sign yet" gate) -
    /// this uses plain booleans for the same effect, verified equivalent by tracing both implementations
    /// against the same gradient sequences. Every result defaults to 0 ("no signal yet" / not enough
    /// history) rather than CryptoSeeker's "key absent from a dictionary", since both collapse to the same
    /// displayed value once read back (TradingChartPage / CheckSeries treats a missing entry as 0 too).
    /// </summary>
    public static class IndicatorChecks
    {
        /// <summary>
        /// RSI 55-65 or below 30 = bullish (1); RSI 30-45 or above 70 = bearish (-1); everything else = 0.
        /// Ranges are intentionally checked independently (not else-if) to match the original exactly - they
        /// don't overlap, so this only matters if the original's ordering was ever meant to let a later
        /// range win, which it never can here.
        /// </summary>
        public static int[] RsiValueInRange(IReadOnlyList<double?> rsi14)
        {
            var result = new int[rsi14.Count];
            for (var i = 0; i < rsi14.Count; i++)
            {
                var rsi = rsi14[i];
                if (rsi == null)
                {
                    continue;
                }

                var value = 0;
                if (rsi >= 55 && rsi <= 65)
                {
                    value = 1;
                }

                if (rsi >= 30 && rsi <= 45)
                {
                    value = -1;
                }

                if (rsi < 30)
                {
                    value = 1;
                }

                if (rsi > 70)
                {
                    value = -1;
                }

                result[i] = value;
            }

            return result;
        }

        public readonly record struct MacdCheckResults(int[] TrendLast10Candles, int[] TrendChangeDirection, int[] HistTrendLast10Candles);

        /// <summary>
        /// All three MACD-based checks share the same 10-candle trailing window per candle, so they're
        /// computed together in one pass exactly like ChecksMacd.Check() did.
        /// </summary>
        public static MacdCheckResults MacdChecks(IReadOnlyList<double?> macdLine, IReadOnlyList<double?> macdHistogram)
        {
            var count = macdLine.Count;
            var trendResult = new int[count];
            var changeResult = new int[count];
            var histResult = new int[count];

            var startIndex = -1;
            for (var i = 0; i < count; i++)
            {
                if (macdLine[i].HasValue)
                {
                    startIndex = i;
                    break;
                }
            }

            if (startIndex == -1)
            {
                return new MacdCheckResults(trendResult, changeResult, histResult);
            }

            // gradients[i]/histGradients[i] mirror ChecksMacd's dictionaries, just backed by arrays sized to
            // the full candle count - index i is only ever read once it's known to be populated (i > startIndex
            // for gradients, i > startIndex where both histogram[i]/[i-1] are non-null for histGradients).
            var gradients = new double?[count];
            var histGradients = new double?[count];
            for (var i = startIndex + 1; i < count; i++)
            {
                gradients[i] = macdLine[i]!.Value - macdLine[i - 1]!.Value;

                if (macdHistogram[i].HasValue && macdHistogram[i - 1].HasValue)
                {
                    histGradients[i] = macdHistogram[i]!.Value - macdHistogram[i - 1]!.Value;
                }
            }

            for (var i = startIndex + 11; i < count; i++)
            {
                var countPositiveGradient = 0;
                var minPos = 0;
                var maxPos = 0;
                var minVal = double.MaxValue;
                var maxVal = double.MinValue;
                for (var n = i - 10; n <= i; n++)
                {
                    if (gradients[n] > 0)
                    {
                        countPositiveGradient++;
                    }

                    var macdAtN = macdLine[n]!.Value;
                    if (macdAtN > maxVal)
                    {
                        maxVal = macdAtN;
                        maxPos = n;
                    }

                    if (macdAtN < minVal)
                    {
                        minVal = macdAtN;
                        minPos = n;
                    }
                }

                var macdAtI = macdLine[i]!.Value;
                if (minPos < maxPos && countPositiveGradient > 5 && maxVal <= macdAtI)
                {
                    trendResult[i] = 1;
                }

                if (maxPos < minPos && countPositiveGradient < 5 && minVal >= macdAtI)
                {
                    trendResult[i] = -1;
                }

                changeResult[i] = DetectStreakReversal(i, n => gradients[n]);
                histResult[i] = DetectStreakReversal(i, n => histGradients[n]);
            }

            return new MacdCheckResults(trendResult, changeResult, histResult);
        }

        /// <summary>
        /// Walks the trailing 10-candle window backward from <paramref name="i"/>: remembers the sign of the
        /// first non-null gradient it sees, then flags a reversal (opposite sign) the moment one appears -
        /// same "first sign, then watch for a flip" behavior as ChecksMacd's gPositiv/gNegativ and
        /// hPositiv/hNegativ counters, which were only ever compared as "&gt; 0" (never actually needed to
        /// count past 1).
        /// </summary>
        private static int DetectStreakReversal(int i, Func<int, double?> gradientAt)
        {
            var seenPositive = false;
            var seenNegative = false;

            for (var n = i; n >= i - 10; n--)
            {
                var grad = gradientAt(n);
                if (grad == null)
                {
                    continue;
                }

                if (seenNegative && grad > 0)
                {
                    return -1;
                }

                if (seenPositive && grad < 0)
                {
                    return 1;
                }

                if (grad > 0)
                {
                    seenPositive = true;
                }
                else if (grad < 0)
                {
                    seenNegative = true;
                }
            }

            return 0;
        }
    }
}
