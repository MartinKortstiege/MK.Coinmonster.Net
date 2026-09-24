namespace CryptoManager.Net.Models.Response;

/// <summary>
/// One indicator's result as the API hands it out.
/// </summary>
/// <remarks>
/// Both <see cref="Bars"/> and <see cref="Levels"/> can carry data at the same time - some indicators draw
/// a time series, some draw price levels, some do both. Consumers should handle whichever is populated
/// rather than assuming one of them.
/// </remarks>
public class ApiTradingViewStudy
{
    public string PineId { get; set; } = string.Empty;
    public string PineVersion { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    /// <summary>Plot titles by position: <c>PlotNames[i]</c> names <c>Bars[n].Values[i]</c>.</summary>
    public IEnumerable<string> PlotNames { get; set; } = [];

    /// <summary>
    /// How TradingView itself renders each plot column, same order/position as <see cref="PlotNames"/> - so
    /// a UI can render a plot as a line, area or marker the way TradingView's own chart does, instead of
    /// guessing from the title. See <see cref="ApiTradingViewPlot"/>.
    /// </summary>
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
    /// <summary>Line, Box, Label or Polyline.</summary>
    public string Kind { get; set; } = string.Empty;

    public decimal Price { get; set; }

    /// <summary>The second price of a zone; null for single-price objects.</summary>
    public decimal? PriceTo { get; set; }

    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public string? Text { get; set; }

    /// <summary>ARGB as TradingView reports it, so the UI can draw the indicator's own colours.</summary>
    public long? Color { get; set; }
}

/// <summary>A script's declared inputs and plots, without running it.</summary>
public class ApiTradingViewScript
{
    public string PineId { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public IEnumerable<ApiTradingViewScriptInput> Inputs { get; set; } = [];
    public IEnumerable<string> PlotNames { get; set; } = [];
    public IEnumerable<ApiTradingViewPlot> Plots { get; set; } = [];
}

/// <summary>One declared input of a script.</summary>
public class ApiTradingViewScriptInput
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string? DefaultValue { get; set; }
}

/// <summary>
/// How TradingView renders one plot column - mirrors <c>PinePlot</c> on the server. See that type's own doc
/// comment (verified live against "Wellenanker") for what each field means and which ones are meaningful
/// for which <see cref="Kind"/>.
/// </summary>
public class ApiTradingViewPlot
{
    public string Id { get; set; } = string.Empty;

    /// <summary>"line", "shapes", "colorer" or "alertcondition".</summary>
    public string Kind { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    /// <summary>For Kind "colorer": which other plot's id this recolors per bar.</summary>
    public string? ColorerTargetId { get; set; }

    /// <summary>For Kind "line": Pine's numeric plot style - 0 = Line, 4 = Area seen so far.</summary>
    public int? LineStyle { get; set; }

    /// <summary>For Kind "shapes": TradingView's shape id, e.g. "shape_circle" or "shape_diamond".</summary>
    public string? ShapeStyle { get; set; }

    /// <summary>For Kind "shapes": Pine's marker size keyword ("tiny", "small", ...).</summary>
    public string? Size { get; set; }

    /// <summary>The script's default colour, packed ARGB.</summary>
    public long? Color { get; set; }

    /// <summary>For Kind "line": Pine's default line width.</summary>
    public int? LineWidth { get; set; }
}
