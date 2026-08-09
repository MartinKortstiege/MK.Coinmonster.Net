using System.Globalization;

namespace CryptoManager.Net.UI.Components.Futures
{
    /// <summary>
    /// Hand-rolled SVG geometry for the Portfolio tab's stacked daily-P&amp;L chart, in the same spirit as
    /// Copytrading's CopyPerformanceChartGeometry. Built as pure C# (no JS) because MudBlazor's own
    /// ChartType.StackedBar always stacks a day's segments upward from a fixed bottom baseline
    /// (MudBlazor.Charts.StackedBar.GenerateStackedBars, confirmed by decompiling MudBlazor.dll 8.14.0) -
    /// it has no concept of a zero baseline or negative segments, so a losing day would render wrong. This
    /// class instead splits each day's segments into a positive stack (growing up from a shared zero line)
    /// and a negative stack (growing down from it), sized so both the tallest positive and tallest negative
    /// day fit the fixed plot height.
    /// </summary>
    public sealed class PortfolioDailyChartGeometry
    {
        private const int W = 820, H = 280, PadL = 54, PadR = 16, PadT = 16, PadB = 34;
        private const int PlotWConst = W - PadL - PadR;
        private const int PlotHConst = H - PadT - PadB;

        // Instance wrappers so Razor markup (bound via an instance reference) doesn't trip CS0176 on the
        // consts above - same workaround CopyPerformanceChartGeometry already uses.
        public int WProp => W;
        public int HProp => H;
        public int PadLProp => PadL;
        public int PlotW { get; } = PlotWConst;
        public int PlotH { get; } = PlotHConst;

        public sealed record Bar(double X, double Y, double Width, double Height, string Color, string Tooltip);

        public List<Bar> Bars { get; private init; } = new();
        public double BaselineY { get; private init; }
        public List<(double X, string Label)> DayLabels { get; private init; } = new();
        public List<(double Y, string Label)> YTicks { get; private init; } = new();

        /// <param name="dates">One entry per day, oldest first.</param>
        /// <param name="series">One entry per account: display name, legend/segment color, and one value per
        /// day (same length/order as <paramref name="dates"/> - already converted to whatever unit
        /// <paramref name="unitSuffix"/> describes, e.g. raw USDT or a percent-of-equity figure).</param>
        /// <param name="unitSuffix">Appended to tooltip/axis values, e.g. " USDT" or "%".</param>
        public static PortfolioDailyChartGeometry Build(List<DateTime> dates, List<(string Name, string Color, double[] Values)> series, string unitSuffix)
        {
            var n = dates.Count;
            if (n == 0)
                return new PortfolioDailyChartGeometry();

            var slot = (double)PlotWConst / n;
            var barW = slot * 0.56;

            var dayStacks = new List<List<(string Name, string Color, double V)>>(n);
            double maxPos = 0, maxNeg = 0;
            for (var d = 0; d < n; d++)
            {
                var segs = new List<(string, string, double)>(series.Count);
                double pos = 0, neg = 0;
                foreach (var s in series)
                {
                    var v = d < s.Values.Length ? s.Values[d] : 0;
                    segs.Add((s.Name, s.Color, v));
                    if (v >= 0) pos += v; else neg += -v;
                }
                dayStacks.Add(segs);
                maxPos = Math.Max(maxPos, pos);
                maxNeg = Math.Max(maxNeg, neg);
            }

            var range = maxPos + maxNeg;
            if (range == 0) range = 1;
            var scale = PlotHConst / range;
            var baselineY = PadT + maxPos * scale;

            var bars = new List<Bar>();
            var dayLabels = new List<(double, string)>();
            for (var i = 0; i < n; i++)
            {
                var x = PadL + i * slot + (slot - barW) / 2;
                double cumPos = 0, cumNeg = 0;
                foreach (var (name, color, v) in dayStacks[i])
                {
                    var h = Math.Abs(v) * scale;
                    if (h < 0.2)
                        continue;

                    double y;
                    if (v >= 0) { y = baselineY - cumPos - h; cumPos += h; }
                    else { y = baselineY + cumNeg; cumNeg += h; }

                    var tooltip = $"{name}: {(v >= 0 ? "+" : "-")}{Math.Abs(v).ToString("0.00", CultureInfo.InvariantCulture)}{unitSuffix}";
                    bars.Add(new Bar(x, y, barW, Math.Max(h, 1), color, tooltip));
                }
                dayLabels.Add((x + barW / 2, dates[i].ToString("dd.MM")));
            }

            var yTicks = new List<(double, string)>
            {
                (PadT, FormatTick(maxPos, unitSuffix)),
                (baselineY, "0"),
                (PadT + PlotHConst, maxNeg == 0 ? "0" : "-" + FormatTick(maxNeg, unitSuffix)),
            };

            return new PortfolioDailyChartGeometry
            {
                Bars = bars,
                BaselineY = baselineY,
                DayLabels = dayLabels,
                YTicks = yTicks,
            };
        }

        private static string FormatTick(double v, string unitSuffix) =>
            unitSuffix == "%" ? v.ToString("0.0", CultureInfo.InvariantCulture) + "%" : v.ToString("0", CultureInfo.InvariantCulture);
    }
}
