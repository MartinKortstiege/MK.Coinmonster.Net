namespace CoinMonsterMaui.Net.Models
{
    /// <summary>
    /// Own copy of CryptoManager.Net.Server's TradingView response shapes (Models/Response/ApiTradingViewStudy.cs),
    /// same pattern as <see cref="ApiKline"/> above - this app has no reference to the server project, only
    /// to its wire shapes.
    /// </summary>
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
        public string Kind { get; set; } = string.Empty;
        public decimal Price { get; set; }
        public decimal? PriceTo { get; set; }
        public DateTime? From { get; set; }
        public DateTime? To { get; set; }
        public string? Text { get; set; }
        public long? Color { get; set; }
    }

    /// <summary>
    /// How TradingView renders one plot column - "line" (LineStyle 0 = Line, 4 = Area), "shapes"
    /// (plotshape/plotchar marker, sized via Size), "colorer" (recolors ColorerTargetId per bar, no value
    /// of its own) or "alertcondition" (no value at all). See the server's PinePlot for the full rationale.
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
}
