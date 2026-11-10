using CryptoManager.Net.Charts.Abstractions;

namespace CryptoManager.Net.Indicators
{
    /// <summary>
    /// Standalone DEMA/RSI/MACD/Heikin-Ashi math, hand-written for CoinMonsterMaui.Net rather than referencing
    /// CryptoSeeker.Net's vendored NetTrader.Indicator library - that library's project file has a hard
    /// ProjectReference on Mko.CryptoSeeker.DomainModel (only needed for one convenience overload,
    /// Load(Candle[])), which would drag CryptoSeeker's whole domain model into this dependency graph for no
    /// functional reason. The formulas themselves are standard (Wilder RSI, EMA-based MACD/DEMA, unsmoothed
    /// Heikin-Ashi) and match what SymbolDataService.cs computes via NetTrader.Indicator.
    /// Operates on doubles (not decimal) - indicators are inherently approximate/statistical, matching how
    /// NetTrader.Indicator itself works.
    ///
    /// Originally lived inside CoinMonsterMaui.Net itself; moved into this standalone library (referencing
    /// only CryptoManager.Net.Charts.Abstractions for <see cref="ChartCandle"/> since I1 - no Razor/Blazor,
    /// nothing MAUI/host-specific) so a second host - the Blazor WASM CryptoManager.Net.UI app, the DCA bot
    /// (CryptoManager.Net.Bots.Indicators) and later CryptoManager.Net's own server - can compute the exact
    /// same indicators instead of reimplementing this math.
    /// </summary>
    public static class IndicatorMath
    {
        /// <summary>
        /// Exponential moving average over a (possibly already-nullable, e.g. chained on top of another
        /// indicator's output) series. Seeds at the first point where <paramref name="period"/> consecutive
        /// non-null values are available (a simple average of that window), then continues the standard EMA
        /// recurrence from there - every index before the seed is null, matching a normal EMA's warm-up gap.
        /// </summary>
        public static double?[] Ema(IReadOnlyList<double?> source, int period)
        {
            var result = new double?[source.Count];
            var multiplier = 2.0 / (period + 1);

            var consecutive = 0;
            var seedIndex = -1;
            for (var i = 0; i < source.Count; i++)
            {
                if (source[i].HasValue)
                {
                    consecutive++;
                    if (consecutive == period)
                    {
                        seedIndex = i;
                        break;
                    }
                }
                else
                {
                    consecutive = 0;
                }
            }

            if (seedIndex == -1)
            {
                return result;
            }

            var sum = 0.0;
            for (var i = seedIndex - period + 1; i <= seedIndex; i++)
            {
                sum += source[i]!.Value;
            }

            var ema = sum / period;
            result[seedIndex] = ema;

            for (var i = seedIndex + 1; i < source.Count; i++)
            {
                if (!source[i].HasValue)
                {
                    continue;
                }

                ema = (source[i]!.Value - ema) * multiplier + ema;
                result[i] = ema;
            }

            return result;
        }

        public static double?[] Ema(IReadOnlyList<double> source, int period) =>
            Ema(source.Select(x => (double?)x).ToArray(), period);

        /// <summary>DEMA = 2*EMA - EMA(EMA) - reduces the lag of a plain EMA.</summary>
        public static double?[] Dema(IReadOnlyList<double> closes, int period)
        {
            var ema1 = Ema(closes, period);
            var ema2 = Ema(ema1, period);

            var result = new double?[closes.Count];
            for (var i = 0; i < closes.Count; i++)
            {
                if (ema1[i].HasValue && ema2[i].HasValue)
                {
                    result[i] = 2 * ema1[i]!.Value - ema2[i]!.Value;
                }
            }

            return result;
        }

        /// <summary>Wilder-smoothed RSI - first <paramref name="period"/> entries are null (no seed yet).</summary>
        public static double?[] Rsi(IReadOnlyList<double> closes, int period)
        {
            var result = new double?[closes.Count];
            if (closes.Count <= period)
            {
                return result;
            }

            var gainSum = 0.0;
            var lossSum = 0.0;
            for (var i = 1; i <= period; i++)
            {
                var change = closes[i] - closes[i - 1];
                if (change > 0)
                {
                    gainSum += change;
                }
                else
                {
                    lossSum -= change;
                }
            }

            var avgGain = gainSum / period;
            var avgLoss = lossSum / period;
            result[period] = ToRsi(avgGain, avgLoss);

            for (var i = period + 1; i < closes.Count; i++)
            {
                var change = closes[i] - closes[i - 1];
                var gain = change > 0 ? change : 0;
                var loss = change < 0 ? -change : 0;
                avgGain = (avgGain * (period - 1) + gain) / period;
                avgLoss = (avgLoss * (period - 1) + loss) / period;
                result[i] = ToRsi(avgGain, avgLoss);
            }

            return result;
        }

        private static double ToRsi(double avgGain, double avgLoss)
        {
            if (avgLoss == 0)
            {
                return 100;
            }

            var rs = avgGain / avgLoss;
            return 100 - 100 / (1 + rs);
        }

        /// <summary>Standard MACD(12,26,9): Line = fastEMA-slowEMA, Signal = EMA(Line), Histogram = Line-Signal.</summary>
        public static (double?[] Line, double?[] Signal, double?[] Histogram) Macd(IReadOnlyList<double> closes, int fast = 12, int slow = 26, int signal = 9)
        {
            var fastEma = Ema(closes, fast);
            var slowEma = Ema(closes, slow);

            var line = new double?[closes.Count];
            for (var i = 0; i < closes.Count; i++)
            {
                if (fastEma[i].HasValue && slowEma[i].HasValue)
                {
                    line[i] = fastEma[i]!.Value - slowEma[i]!.Value;
                }
            }

            var signalLine = Ema(line, signal);

            var histogram = new double?[closes.Count];
            for (var i = 0; i < closes.Count; i++)
            {
                if (line[i].HasValue && signalLine[i].HasValue)
                {
                    histogram[i] = line[i]!.Value - signalLine[i]!.Value;
                }
            }

            return (line, signalLine, histogram);
        }

        public enum VwapResetPeriod
        {
            Day,
            Week,
            Month
        }

        /// <summary>
        /// Cumulative typical-price VWAP, restarting the sum at each index in <paramref name="anchorIndices"/>
        /// (running to just before the next anchor, or to the end of the data for the last one). Ported from
        /// NetTrader.Indicator's VwapMath.FillSegments/FillSegment - shared by every VWAP variant below, which
        /// only differ in how they pick anchor points. <paramref name="firstSegmentBaseline"/> seeds the very
        /// first segment's running sums (see PeriodicVwap's own doc comment on why that's needed) - every
        /// other segment always starts fresh at zero since its anchor IS the true reset point.
        /// </summary>
        private static double?[] FillVwapSegments(IReadOnlyList<ChartCandle> candles, IReadOnlyList<int> anchorIndices, (double PriceVolume, double Volume)? firstSegmentBaseline = null)
            => FillVwapSegments(candles.Count, i => ((double)candles[i].High + (double)candles[i].Low + (double)candles[i].Close) / 3.0,
                i => (double)candles[i].Volume, anchorIndices, firstSegmentBaseline);

        /// <summary>The VWAP accumulation itself, over any candle representation - the typical price is
        /// (high + low + close) / 3 in double, exactly as the chart's candles always computed it.</summary>
        private static double?[] FillVwapSegments(int count, Func<int, double> typicalPriceAt, Func<int, double> volumeAt, IReadOnlyList<int> anchorIndices,
            (double PriceVolume, double Volume)? firstSegmentBaseline)
        {
            var result = new double?[count];
            for (var a = 0; a < anchorIndices.Count; a++)
            {
                var segmentStart = anchorIndices[a];
                var segmentEnd = a + 1 < anchorIndices.Count ? anchorIndices[a + 1] - 1 : count - 1;

                var cumulativePriceVolume = 0.0;
                var cumulativeVolume = 0.0;
                if (a == 0 && firstSegmentBaseline is { } baseline)
                {
                    cumulativePriceVolume = baseline.PriceVolume;
                    cumulativeVolume = baseline.Volume;
                }

                for (var i = segmentStart; i <= segmentEnd; i++)
                {
                    var typicalPrice = typicalPriceAt(i);
                    var volume = volumeAt(i);
                    cumulativePriceVolume += typicalPrice * volume;
                    cumulativeVolume += volume;
                    result[i] = cumulativeVolume > 0 ? cumulativePriceVolume / cumulativeVolume : null;
                }
            }

            return result;
        }

        /// <summary>
        /// VWAP restarting its cumulative sum at the first candle of each UTC calendar day / Monday-start
        /// week / calendar month - a true session VWAP, not a rolling window.
        /// </summary>
        /// <param name="firstSegmentBaseline">
        /// A pre-computed (sum of typicalPrice*volume, sum of volume) covering the gap between the period's
        /// real start and <paramref name="candles"/>' own first entry, when the caller's loaded window
        /// doesn't reach back that far - which is the common case for "Month"/"Week" at a fine display
        /// interval (candles is whatever the chart currently has loaded, e.g. ~400 1-minute candles = a few
        /// hours, nowhere near a full month). Without this, index 0 of whatever window happens to be loaded
        /// is silently treated as the period's start, computing "VWAP since the window began" while still
        /// labeled "VWAP Month" - reported live as VWAP Month showing a wildly wrong value (drawn well below
        /// the real price) right after switching from a coarse interval (15m, whose wider window happened to
        /// reach the true month start) to a fine one (1m, whose narrow window doesn't). Omit this (or pass
        /// null) when the window already covers the whole period.
        /// </param>
        public static double?[] PeriodicVwap(IReadOnlyList<ChartCandle> candles, VwapResetPeriod period, (double PriceVolume, double Volume)? firstSegmentBaseline = null)
        {
            if (candles.Count == 0)
            {
                return [];
            }

            var periodStarts = new List<int> { 0 };
            for (var i = 1; i < candles.Count; i++)
            {
                if (IsNewVwapPeriod(candles[i - 1].OpenTime, candles[i].OpenTime, period))
                {
                    periodStarts.Add(i);
                }
            }

            return FillVwapSegments(candles, periodStarts, firstSegmentBaseline);
        }

        /// <summary>
        /// <see cref="PeriodicVwap(IReadOnlyList{ChartCandle}, VwapResetPeriod, ValueTuple{double, double}?)"/> over
        /// plain columns (open times UTC, high, low, close, volume) - for callers with their own candle type (the DCA
        /// bot's 1m series over years), so they don't have to build a <see cref="ChartCandle"/> per candle. Same
        /// arithmetic, same result.
        /// </summary>
        public static double?[] PeriodicVwap(IReadOnlyList<DateTime> openTimes, IReadOnlyList<double> high, IReadOnlyList<double> low,
            IReadOnlyList<double> close, IReadOnlyList<double> volume, VwapResetPeriod period)
        {
            var count = openTimes.Count;
            if (count == 0)
            {
                return [];
            }

            var periodStarts = new List<int> { 0 };
            for (var i = 1; i < count; i++)
            {
                if (IsNewVwapPeriod(openTimes[i - 1], openTimes[i], period))
                {
                    periodStarts.Add(i);
                }
            }

            return FillVwapSegments(count, i => (high[i] + low[i] + close[i]) / 3.0, i => volume[i], periodStarts, null);
        }

        /// <summary>Simple moving average over a nullable series: the mean of the last <paramref name="period"/>
        /// values, null until <paramref name="period"/> consecutive non-null values exist (a null resets the window).</summary>
        public static double?[] Sma(IReadOnlyList<double?> source, int period)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(period);
            var result = new double?[source.Count];
            var consecutive = 0;
            for (var i = 0; i < source.Count; i++)
            {
                if (!source[i].HasValue)
                {
                    consecutive = 0;
                    continue;
                }

                consecutive++;
                if (consecutive >= period)
                {
                    var sum = 0.0;
                    for (var n = i - period + 1; n <= i; n++)
                    {
                        sum += source[n]!.Value;
                    }

                    result[i] = sum / period;
                }
            }

            return result;
        }

        /// <summary>
        /// WaveTrend oscillator - the open formula published by LazyBear on TradingView ("WaveTrend Oscillator [WT]"):
        /// ap = (high + low + close) / 3, esa = EMA(ap, n1), d = EMA(|ap − esa|, n1), ci = (ap − esa) / (0.015 · d),
        /// wt1 = EMA(ci, n2), wt2 = SMA(wt1, 4). The EMAs seed like <see cref="Ema(IReadOnlyList{double?}, int)"/>
        /// (simple average of the first values) - after the warm-up the same as TradingView's. Null where d is 0.
        /// </summary>
        public static (double?[] Wt1, double?[] Wt2) WaveTrend(IReadOnlyList<double> high, IReadOnlyList<double> low, IReadOnlyList<double> close,
            int channelLength = 10, int averageLength = 21, int signalLength = 4)
        {
            var count = close.Count;
            var typical = new double?[count];
            for (var i = 0; i < count; i++)
            {
                typical[i] = (high[i] + low[i] + close[i]) / 3.0;
            }

            var esa = Ema(typical, channelLength);
            var deviation = new double?[count];
            for (var i = 0; i < count; i++)
            {
                if (esa[i].HasValue)
                {
                    deviation[i] = Math.Abs(typical[i]!.Value - esa[i]!.Value);
                }
            }

            var d = Ema(deviation, channelLength);
            var ci = new double?[count];
            for (var i = 0; i < count; i++)
            {
                if (esa[i].HasValue && d[i] is { } dev && dev != 0)
                {
                    ci[i] = (typical[i]!.Value - esa[i]!.Value) / (0.015 * dev);
                }
            }

            var wt1 = Ema(ci, averageLength);
            return (wt1, Sma(wt1, signalLength));
        }

        private static bool IsNewVwapPeriod(DateTime previous, DateTime current, VwapResetPeriod period) => period switch
        {
            VwapResetPeriod.Day => previous.Date != current.Date,
            VwapResetPeriod.Week => StartOfWeek(previous) != StartOfWeek(current),
            VwapResetPeriod.Month => previous.Year != current.Year || previous.Month != current.Month,
            _ => throw new ArgumentOutOfRangeException(nameof(period))
        };

        /// <summary>The real calendar boundary a period-reset VWAP should start accumulating from, given
        /// some reference point in time (typically "now", i.e. the most recent loaded candle) - used to
        /// figure out whether the loaded window reaches back far enough, and if not, how far back a baseline
        /// fetch needs to cover (see PeriodicVwap's firstSegmentBaseline).</summary>
        public static DateTime GetPeriodStart(DateTime reference, VwapResetPeriod period) => period switch
        {
            VwapResetPeriod.Day => reference.Date,
            VwapResetPeriod.Week => StartOfWeek(reference),
            VwapResetPeriod.Month => new DateTime(reference.Year, reference.Month, 1, 0, 0, 0, DateTimeKind.Utc),
            _ => throw new ArgumentOutOfRangeException(nameof(period))
        };

        private static DateTime StartOfWeek(DateTime date)
        {
            var diff = ((int)date.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
            return date.Date.AddDays(-diff);
        }

        /// <summary>
        /// VWAP re-anchored every time a new high is made within the currently loaded candle window - not a
        /// true whole-history all-time-high (this only ever sees whatever candles were passed in).
        /// </summary>
        public static double?[] AllTimeHighAnchoredVwap(IReadOnlyList<ChartCandle> candles)
        {
            if (candles.Count == 0)
            {
                return [];
            }

            var anchorIndices = new List<int> { 0 };
            var runningHigh = candles[0].High;
            for (var i = 1; i < candles.Count; i++)
            {
                if (candles[i].High > runningHigh)
                {
                    runningHigh = candles[i].High;
                    anchorIndices.Add(i);
                }
            }

            return FillVwapSegments(candles, anchorIndices);
        }

        /// <summary>
        /// <see cref="AllTimeHighAnchoredVwap(IReadOnlyList{ChartCandle})"/> over plain columns (DCA-20, the bot's
        /// <c>avwap(ath)</c>): re-anchored at every new high, so at each candle it is the VWAP since the highest high up to
        /// that candle - over whatever history is passed in (the whole archive for the bot).
        /// </summary>
        public static double?[] AllTimeHighAnchoredVwap(IReadOnlyList<double> high, IReadOnlyList<double> low, IReadOnlyList<double> close,
            IReadOnlyList<double> volume)
        {
            var count = high.Count;
            if (count == 0)
            {
                return [];
            }

            var anchorIndices = new List<int> { 0 };
            var runningHigh = high[0];
            for (var i = 1; i < count; i++)
            {
                if (high[i] > runningHigh)
                {
                    runningHigh = high[i];
                    anchorIndices.Add(i);
                }
            }

            return FillVwapSegments(count, i => (high[i] + low[i] + close[i]) / 3.0, i => volume[i], anchorIndices, null);
        }

        /// <summary>
        /// The swing anchored VWAPs WITHOUT hindsight (DCA-20, the bot's <c>avwap(swinghigh|swinglow,p)</c>): the same
        /// zigzag pivots as <see cref="SwingAnchoredVwap"/>, but a pivot only counts from the candle that confirms it (the
        /// move of <paramref name="minSwingPercent"/> away). From there on the value is the VWAP from the pivot to the
        /// current candle; before the first confirmation it is null. The chart's variant draws the line from the pivot on,
        /// earlier than a bot could have known it.
        /// </summary>
        public static (double?[] FromLastSwingHigh, double?[] FromLastSwingLow) ConfirmedSwingAnchoredVwap(IReadOnlyList<double> high,
            IReadOnlyList<double> low, IReadOnlyList<double> close, IReadOnlyList<double> volume, double minSwingPercent = 2.0)
        {
            var count = high.Count;
            if (count == 0)
            {
                return ([], []);
            }

            var pivots = FindSwingPivots(count, i => high[i], i => low[i], minSwingPercent);
            return (Confirmed(pivots.Where(p => p.IsHigh)), Confirmed(pivots.Where(p => !p.IsHigh)));

            double?[] Confirmed(IEnumerable<(int Index, bool IsHigh, int ConfirmedAt)> anchors)
            {
                var result = new double?[count];
                var list = anchors.ToList();
                for (var a = 0; a < list.Count; a++)
                {
                    var (anchor, _, confirmedAt) = list[a];
                    var until = a + 1 < list.Count ? list[a + 1].ConfirmedAt : count;
                    var priceVolume = 0.0;
                    var totalVolume = 0.0;
                    for (var i = anchor; i < until; i++)
                    {
                        priceVolume += (high[i] + low[i] + close[i]) / 3.0 * volume[i];
                        totalVolume += volume[i];
                        if (i >= confirmedAt)
                        {
                            result[i] = totalVolume > 0 ? priceVolume / totalVolume : null;
                        }
                    }
                }

                return result;
            }
        }

        /// <summary>
        /// Two VWAP series, each re-anchored at the last confirmed zigzag swing high/low (a pivot is only
        /// confirmed once price has since moved at least <paramref name="minSwingPercent"/> away from it in
        /// the opposite direction). Candles before the first confirmed pivot are null. Ported from
        /// NetTrader.Indicator's SwingAnchoredVwap - see its own doc comment on why this is necessarily a
        /// hindsight/batch computation (candle k isn't known to be a pivot until a later candle confirms it),
        /// same as TradingView's own pivot-anchored VWAP.
        /// </summary>
        public static (double?[] FromLastSwingHigh, double?[] FromLastSwingLow) SwingAnchoredVwap(IReadOnlyList<ChartCandle> candles, double minSwingPercent = 2.0)
        {
            if (candles.Count == 0)
            {
                return ([], []);
            }

            var pivots = FindSwingPivots(candles.Count, i => (double)candles[i].High, i => (double)candles[i].Low, minSwingPercent);
            var highs = FillVwapSegments(candles, pivots.Where(p => p.IsHigh).Select(p => p.Index).ToArray());
            var lows = FillVwapSegments(candles, pivots.Where(p => !p.IsHigh).Select(p => p.Index).ToArray());
            return (highs, lows);
        }

        /// <summary>The zigzag pivots: <c>Index</c> the extreme candle, <c>ConfirmedAt</c> the candle whose move of
        /// <paramref name="minSwingPercent"/> the other way made it a pivot.</summary>
        private static List<(int Index, bool IsHigh, int ConfirmedAt)> FindSwingPivots(int count, Func<int, double> highAt, Func<int, double> lowAt,
            double minSwingPercent)
        {
            var pivots = new List<(int Index, bool IsHigh, int ConfirmedAt)>();
            var direction = 0; // 0 = undetermined, 1 = tracking a candidate high, -1 = tracking a candidate low
            var extremeIndex = 0;
            var extremeHigh = highAt(0);
            var extremeLow = lowAt(0);

            for (var i = 1; i < count; i++)
            {
                var high = highAt(i);
                var low = lowAt(i);

                if (direction >= 0)
                {
                    if (high >= extremeHigh)
                    {
                        extremeHigh = high;
                        extremeIndex = i;
                        direction = 1;
                        continue;
                    }

                    if (extremeHigh > 0 && low <= extremeHigh * (1 - minSwingPercent / 100))
                    {
                        pivots.Add((extremeIndex, true, i));
                        direction = -1;
                        extremeLow = low;
                        extremeIndex = i;
                        continue;
                    }
                }

                if (direction <= 0)
                {
                    if (low <= extremeLow)
                    {
                        extremeLow = low;
                        extremeIndex = i;
                        direction = -1;
                        continue;
                    }

                    if (extremeLow > 0 && high >= extremeLow * (1 + minSwingPercent / 100))
                    {
                        pivots.Add((extremeIndex, false, i));
                        direction = 1;
                        extremeHigh = high;
                        extremeIndex = i;
                    }
                }
            }

            return pivots;
        }

        /// <summary>
        /// Unsmoothed Heikin-Ashi (matches NetTrader.Indicator's HAMA with period 1, which is what
        /// SymbolDataService uses for the chart's actual Heikin-Ashi candle display - the smoothed
        /// HAMA_20/HAMA_5 variants are a different, EMA-pre-smoothed indicator this app doesn't need).
        /// </summary>
        public static (double?[] Open, double?[] High, double?[] Low, double?[] Close) HeikinAshi(IReadOnlyList<ChartCandle> candles)
        {
            var open = new double?[candles.Count];
            var high = new double?[candles.Count];
            var low = new double?[candles.Count];
            var close = new double?[candles.Count];

            for (var i = 0; i < candles.Count; i++)
            {
                var c = candles[i];
                var haClose = ((double)c.Open + (double)c.High + (double)c.Low + (double)c.Close) / 4.0;
                var haOpen = i == 0
                    ? ((double)c.Open + (double)c.Close) / 2.0
                    : (open[i - 1]!.Value + close[i - 1]!.Value) / 2.0;
                var haHigh = Math.Max((double)c.High, Math.Max(haOpen, haClose));
                var haLow = Math.Min((double)c.Low, Math.Min(haOpen, haClose));

                open[i] = haOpen;
                high[i] = haHigh;
                low[i] = haLow;
                close[i] = haClose;
            }

            return (open, high, low, close);
        }
    }
}
