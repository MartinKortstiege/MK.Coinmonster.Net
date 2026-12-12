namespace Mko.CryptoSeeker.Services.CryptoManagerClient.Dto
{
    /// <summary>
    /// One TradingView indicator as the CryptoManager server hands it out.
    /// </summary>
    /// <remarks>
    /// <see cref="Bars"/> and <see cref="Levels"/> can both carry data: some indicators produce a time
    /// series, some draw price levels, some do both. "Liquidation Levels" for instance has no series at all
    /// - reading only <see cref="Bars"/> would show nothing.
    /// </remarks>
    public class ApiTradingViewStudy
    {
        public string PineId { get; set; } = string.Empty;
        public string PineVersion { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;

        /// <summary>Plot titles by position: <c>PlotNames[i]</c> names <c>Bars[n].Values[i]</c>.</summary>
        public IEnumerable<string> PlotNames { get; set; } = [];

        /// <summary>How TradingView itself renders each plot column, same position as
        /// <see cref="PlotNames"/> - see <see cref="ApiTradingViewPlot"/>.</summary>
        public IEnumerable<ApiTradingViewPlot> Plots { get; set; } = [];

        public IEnumerable<ApiTradingViewStudyBar> Bars { get; set; } = [];
        public IEnumerable<ApiTradingViewLevel> Levels { get; set; } = [];
    }

    /// <summary>
    /// How TradingView renders one plot column. Verified live against "Wellenanker"
    /// (2026-09-21): "line" (a real value; <see cref="LineStyle"/> 0 = Line, 4 = Area), "shapes" (a
    /// plotshape/plotchar marker, sized via <see cref="Size"/> - "tiny" vs. "small" is the small-dot/
    /// big-dot distinction), "colorer" (recolors <see cref="ColorerTargetId"/> per bar, no series of its
    /// own) or "alertcondition" (no value at all, not something to render).
    /// </summary>
    public class ApiTradingViewPlot
    {
        public string Id { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string? ColorerTargetId { get; set; }
        public int? LineStyle { get; set; }
        public string? ShapeStyle { get; set; }
        public string? Size { get; set; }
        public long? Color { get; set; }
        public int? LineWidth { get; set; }
    }

    /// <summary>One row of an indicator's time series.</summary>
    public class ApiTradingViewStudyBar
    {
        public DateTime Time { get; set; }

        /// <summary>Positional values; null where the indicator has no value at this candle.</summary>
        public IEnumerable<decimal?> Values { get; set; } = [];
    }

    /// <summary>A price level, zone or label drawn by an indicator.</summary>
    public class ApiTradingViewLevel
    {
        /// <summary>Line, Box, Label or Polyline.</summary>
        public string Kind { get; set; } = string.Empty;

        public decimal Price { get; set; }
        public decimal? PriceTo { get; set; }
        public DateTime? From { get; set; }
        public DateTime? To { get; set; }
        public string? Text { get; set; }

        /// <summary>ARGB as TradingView reports it.</summary>
        public long? Color { get; set; }
    }
}
