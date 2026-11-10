namespace CryptoManager.Net.Indicators
{
    /// <summary>One volume profile: <see cref="Volumes"/>[k] is the volume traded in [Low + k·Step, Low + (k+1)·Step).</summary>
    /// <param name="Poc">Point of control: middle of the bin with the most volume (a tie goes to the bin nearer the last close).</param>
    /// <param name="ValueAreaHigh">Upper edge of the value area (70 % of the volume around the POC).</param>
    /// <param name="ValueAreaLow">Lower edge of the value area.</param>
    public sealed record VolumeProfileResult(double Low, double Step, double[] Volumes, double Poc, double ValueAreaHigh, double ValueAreaLow);

    /// <summary>
    /// Volume profile, POC and value area (DCA-20, ARCHITEKTUR §9.8 A): every candle spreads its volume evenly over its
    /// range low–high, on price bins of width <c>max(tick, range/200)</c> of the whole profile; a candle without range puts
    /// all of it into the bin of its price. Deterministic - the same candles always give the same profile.
    /// </summary>
    public static class VolumeProfile
    {
        public const int Bins = 200;

        /// <summary>Share of the volume the value area holds.</summary>
        public const double ValueAreaShare = 0.7;

        /// <summary>The profile of the candles [<paramref name="start"/>, <paramref name="end"/>); null without volume.</summary>
        /// <param name="tick">The symbol's price step - the bins are never finer (0 = no lower bound).</param>
        public static VolumeProfileResult? Compute(IReadOnlyList<double> high, IReadOnlyList<double> low, IReadOnlyList<double> close,
            IReadOnlyList<double> volume, int start, int end, double tick = 0)
        {
            if (end <= start)
            {
                return null;
            }

            var profileLow = double.MaxValue;
            var profileHigh = double.MinValue;
            var total = 0.0;
            for (var i = start; i < end; i++)
            {
                profileLow = Math.Min(profileLow, low[i]);
                profileHigh = Math.Max(profileHigh, high[i]);
                total += volume[i];
            }

            if (total <= 0)
            {
                return null;
            }

            var step = Math.Max(tick, (profileHigh - profileLow) / Bins);
            if (step <= 0)
            {
                // One price only: the whole profile is that price.
                return new VolumeProfileResult(profileLow, 0, [total], profileLow, profileLow, profileLow);
            }

            var count = Math.Max(1, (int)Math.Ceiling((profileHigh - profileLow) / step));
            var volumes = new double[count];
            for (var i = start; i < end; i++)
            {
                var v = volume[i];
                if (v <= 0)
                {
                    continue;
                }

                var first = BinOf(low[i]);
                var last = BinOf(high[i]);
                var range = high[i] - low[i];
                if (range <= 0 || first == last)
                {
                    volumes[first] += v;
                    continue;
                }

                // The share of the candle's range that lies in each bin.
                for (var k = first; k <= last; k++)
                {
                    var from = Math.Max(low[i], profileLow + k * step);
                    var to = Math.Min(high[i], profileLow + (k + 1) * step);
                    if (to > from)
                    {
                        volumes[k] += v * (to - from) / range;
                    }
                }
            }

            var lastClose = close[end - 1];
            var poc = 0;
            for (var k = 1; k < count; k++)
            {
                if (volumes[k] > volumes[poc]
                    || (volumes[k] == volumes[poc] && Math.Abs(Middle(k) - lastClose) < Math.Abs(Middle(poc) - lastClose)))
                {
                    poc = k;
                }
            }

            // Value area: from the POC outwards, always the neighbour with more volume (above on a tie) until 70 %.
            var below = poc;
            var above = poc;
            var inArea = volumes[poc];
            while (inArea < ValueAreaShare * total && (below > 0 || above < count - 1))
            {
                var down = below > 0 ? volumes[below - 1] : -1;
                var up = above < count - 1 ? volumes[above + 1] : -1;
                if (up >= down)
                {
                    above++;
                    inArea += volumes[above];
                }
                else
                {
                    below--;
                    inArea += volumes[below];
                }
            }

            return new VolumeProfileResult(profileLow, step, volumes, Middle(poc), profileLow + (above + 1) * step, profileLow + below * step);

            int BinOf(double price) => Math.Clamp((int)((price - profileLow) / step), 0, count - 1);

            double Middle(int bin) => profileLow + (bin + 0.5) * step;
        }

        /// <summary>
        /// For every time in <paramref name="knownAt"/>: the POC of the last period (UTC day/week/month) that had ended by
        /// then - never a period still running, so no value looks into the future. Null when that period isn't completely
        /// in the data (it began before the first candle) or had no volume.
        /// </summary>
        /// <param name="openTimes">Open times (UTC) of the candles the profiles are built from, ascending.</param>
        /// <param name="knownAt">The times the values are wanted for (e.g. candle ends), ascending.</param>
        public static double?[] LastCompletedPeriodPoc(IReadOnlyList<DateTime> openTimes, IReadOnlyList<double> high, IReadOnlyList<double> low,
            IReadOnlyList<double> close, IReadOnlyList<double> volume, IndicatorMath.VwapResetPeriod period, IReadOnlyList<DateTime> knownAt, double tick = 0)
        {
            var result = new double?[knownAt.Count];
            if (openTimes.Count == 0)
            {
                return result;
            }

            // Each period's candles once: [start, end) indices.
            var pocs = new Dictionary<DateTime, double?>();
            var dataStart = openTimes[0];
            var first = 0;
            while (first < openTimes.Count)
            {
                var periodStart = IndicatorMath.GetPeriodStart(openTimes[first], period);
                var last = first + 1;
                while (last < openTimes.Count && IndicatorMath.GetPeriodStart(openTimes[last], period) == periodStart)
                {
                    last++;
                }

                pocs[periodStart] = periodStart >= dataStart ? Compute(high, low, close, volume, first, last, tick)?.Poc : null;
                first = last;
            }

            for (var i = 0; i < knownAt.Count; i++)
            {
                var previous = Previous(IndicatorMath.GetPeriodStart(knownAt[i], period), period);
                result[i] = pocs.GetValueOrDefault(previous);
            }

            return result;
        }

        private static DateTime Previous(DateTime periodStart, IndicatorMath.VwapResetPeriod period) => period switch
        {
            IndicatorMath.VwapResetPeriod.Day => periodStart.AddDays(-1),
            IndicatorMath.VwapResetPeriod.Week => periodStart.AddDays(-7),
            _ => periodStart.AddMonths(-1)
        };
    }
}
