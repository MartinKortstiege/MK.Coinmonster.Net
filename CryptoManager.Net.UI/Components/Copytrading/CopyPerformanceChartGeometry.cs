namespace CryptoManager.Net.UI.Components.Copytrading
{
    /// <summary>
    /// Everything needed to render the hand-rolled SVG performance line chart, computed once per data load
    /// (not per render/hover). Shared between CopyGroupPerformanceChartDialog (Master+Child, both series) and
    /// CopyChildDashboard's inline chart (Child only, Master series omitted). Mirrors the approved Artifact
    /// mockup's SVG-path-generation math, ported to C#.
    /// </summary>
    public sealed class CopyPerformanceChartGeometry
    {
        private const int W = 640, H = 230, PadL = 40, PadR = 16, PadT = 16, PadB = 26;
        private const int PlotWConst = W - PadL - PadR;
        private const int PlotHConst = H - PadT - PadB;

        // Instance wrappers so Razor markup (which binds via an instance reference, e.g. "_geometry.PadL")
        // doesn't trip CS0176 ("member cannot be accessed with an instance reference") on the consts above.
        public int WProp => W;
        public int HProp => H;
        public int PadLProp => PadL;
        public int PadRProp => PadR;
        public int PadTProp => PadT;
        public int PlotW { get; } = PlotWConst;
        public int PlotH { get; } = PlotHConst;

        public DateTime[] Dates { get; private init; } = Array.Empty<DateTime>();
        public decimal[] MasterValues { get; private init; } = Array.Empty<decimal>();
        public decimal[] ChildValues { get; private init; } = Array.Empty<decimal>();
        /// <summary>False when built without a Master series (the single-series Child dashboard chart) -
        /// callers must not render MasterPathD/EndMasterX/EndMasterY when this is false.</summary>
        public bool HasMaster { get; private init; }
        public string MasterPathD { get; private init; } = string.Empty;
        public string ChildPathD { get; private init; } = string.Empty;
        public string AreaPathD { get; private init; } = string.Empty;
        public List<(double Y, string Label)> GridLines { get; private init; } = new();
        public double? ZeroY { get; private init; }
        public List<(double X, string Label)> XTicks { get; private init; } = new();
        public double EndMasterX { get; private init; }
        public double EndMasterY { get; private init; }
        public double EndChildX { get; private init; }
        public double EndChildY { get; private init; }
        public decimal ChildBestDay { get; private init; }
        public decimal ChildWorstDay { get; private init; }

        private decimal _yMin, _yMax;

        public double XAt(int i) => Dates.Length <= 1 ? PadL : PadL + (double)i / (Dates.Length - 1) * PlotW;
        public double YAt(decimal v) => PadT + (1 - (double)((v - _yMin) / (_yMax - _yMin))) * PlotH;

        /// <summary>master = null builds a single-series (Child only) chart - no Master path/gridline
        /// contribution, no end-of-line Master marker.</summary>
        public static CopyPerformanceChartGeometry Build(DateTime[] dates, decimal[] child, decimal[]? master = null)
        {
            var hasMaster = master != null;
            if (dates.Length == 0)
                return new CopyPerformanceChartGeometry { Dates = dates, MasterValues = master ?? Array.Empty<decimal>(), ChildValues = child, HasMaster = hasMaster };

            var all = hasMaster ? master!.Concat(child).ToList() : child.ToList();
            var yMin = all.Min();
            var yMax = all.Max();
            if (yMin == yMax) { yMin -= 1; yMax += 1; }
            var pad = (yMax - yMin) * 0.12m;
            if (pad == 0) pad = 1;
            yMin -= pad;
            yMax += pad;

            var plotW = PlotWConst;
            var plotH = PlotHConst;

            double XAtLocal(int i) => dates.Length <= 1 ? PadL : PadL + (double)i / (dates.Length - 1) * plotW;
            double YAtLocal(decimal v) => PadT + (1 - (double)((v - yMin) / (yMax - yMin))) * plotH;
            static string F(double v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

            string PathFor(decimal[] values)
            {
                var sb = new System.Text.StringBuilder();
                for (var i = 0; i < values.Length; i++)
                {
                    sb.Append(i == 0 ? 'M' : 'L').Append(F(XAtLocal(i))).Append(',').Append(F(YAtLocal(values[i]))).Append(' ');
                }
                return sb.ToString();
            }

            var childPath = PathFor(child);
            var masterPath = hasMaster ? PathFor(master!) : string.Empty;
            var baseline = PadT + plotH;
            var areaPath = childPath + $" L{F(XAtLocal(dates.Length - 1))},{baseline} L{F(XAtLocal(0))},{baseline} Z";

            var gridLines = new List<(double, string)>();
            const int steps = 4;
            for (var s = 0; s <= steps; s++)
            {
                var v = yMin + (yMax - yMin) * s / steps;
                gridLines.Add((YAtLocal(v), v.ToString("0.0") + " USDT"));
            }

            double? zeroY = yMin < 0 && yMax > 0 ? YAtLocal(0) : null;

            var tickCount = Math.Min(5, dates.Length);
            var xTicks = new List<(double, string)>();
            for (var t = 0; t < tickCount; t++)
            {
                var idx = tickCount <= 1 ? 0 : (int)Math.Round((double)t / (tickCount - 1) * (dates.Length - 1));
                xTicks.Add((XAtLocal(idx), dates[idx].ToString("dd.MM")));
            }

            var childDeltas = new List<decimal>();
            for (var i = 1; i < child.Length; i++)
                childDeltas.Add(child[i] - child[i - 1]);

            var result = new CopyPerformanceChartGeometry
            {
                Dates = dates,
                MasterValues = master ?? Array.Empty<decimal>(),
                ChildValues = child,
                HasMaster = hasMaster,
                MasterPathD = masterPath,
                ChildPathD = childPath,
                AreaPathD = areaPath,
                GridLines = gridLines,
                ZeroY = zeroY,
                XTicks = xTicks,
                EndMasterX = hasMaster ? XAtLocal(dates.Length - 1) : 0,
                EndMasterY = hasMaster ? YAtLocal(master![^1]) : 0,
                EndChildX = XAtLocal(dates.Length - 1),
                EndChildY = YAtLocal(child[^1]),
                ChildBestDay = childDeltas.Count > 0 ? childDeltas.Max() : 0m,
                ChildWorstDay = childDeltas.Count > 0 ? childDeltas.Min() : 0m
            };
            result._yMin = yMin;
            result._yMax = yMax;
            return result;
        }
    }
}
