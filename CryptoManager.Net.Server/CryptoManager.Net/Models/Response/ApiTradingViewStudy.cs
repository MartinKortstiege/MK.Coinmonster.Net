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
}

/// <summary>One declared input of a script.</summary>
public class ApiTradingViewScriptInput
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string? DefaultValue { get; set; }
}
