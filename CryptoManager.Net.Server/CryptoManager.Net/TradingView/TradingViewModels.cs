namespace CryptoManager.Net.TradingView;

/// <summary>What to ask TradingView for.</summary>
/// <param name="Symbol">Fully qualified TradingView symbol, e.g. "BINANCE:BTCUSDT".</param>
/// <param name="Interval">TradingView resolution: minutes as a number ("60", "240") or "1D", "1W", "1M".</param>
/// <param name="BarCount">How many candles to load.</param>
/// <param name="PineId">Script id, e.g. "STD;RSI" or "PUB;&lt;hash&gt;".</param>
/// <param name="PineVersion">Script version, or null for the latest one.</param>
/// <param name="InputOverrides">Values for individual inputs, keyed by input id ("in_0"). Everything not
/// listed here keeps the script's own default.</param>
public sealed record TvStudyRequest(
    string Symbol,
    string Interval,
    int BarCount,
    string PineId,
    string? PineVersion = null,
    IReadOnlyDictionary<string, object?>? InputOverrides = null);

/// <summary>One candle of the underlying price series.</summary>
public sealed record TvCandle(
    DateTime OpenTimeUtc,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal Volume);

/// <summary>
/// One row of an indicator's time series. <see cref="Values"/> is positional and lines up with
/// <see cref="TvStudyResult.PlotNames"/>: Values[i] belongs to PlotNames[i].
/// </summary>
public sealed record TvStudyBar(DateTime TimeUtc, decimal?[] Values);

/// <summary>The kind of object a drawing indicator put on the chart.</summary>
public enum TvGraphicKind
{
    Line,
    Box,
    Label,
    Polyline
}

/// <summary>
/// A price level or zone drawn by an indicator.
/// </summary>
/// <remarks>
/// Indicators such as "Liquidation Levels" produce no time series at all - their whole result consists of
/// drawn objects. A level therefore does not belong to a single candle; it spans a time range at one or two
/// price points, which is why this is a separate model instead of another column on a candle.
/// </remarks>
/// <param name="Kind">Which drawing primitive this came from.</param>
/// <param name="Price">The (first) price of the object.</param>
/// <param name="PriceTo">The second price for boxes, null otherwise.</param>
/// <param name="FromUtc">Start of the time range, null if it could not be resolved to a candle.</param>
/// <param name="ToUtc">End of the time range.</param>
/// <param name="Text">The label text, if any.</param>
/// <param name="Color">Colour as ARGB, as TradingView reports it.</param>
/// <param name="Points">For polylines: the full course. Empty for the other kinds.</param>
public sealed record TvPriceLevel(
    TvGraphicKind Kind,
    decimal Price,
    decimal? PriceTo,
    DateTime? FromUtc,
    DateTime? ToUtc,
    string? Text,
    long? Color,
    IReadOnlyList<TvPricePoint> Points);

/// <summary>A single point of a drawn polyline.</summary>
public sealed record TvPricePoint(DateTime? TimeUtc, decimal Price);

/// <summary>
/// Everything TradingView returned for one indicator.
/// </summary>
/// <remarks>
/// Both <see cref="Bars"/> and <see cref="Levels"/> can be populated at the same time: of the three
/// indicators profiled in phase 1, two deliver a time series *and* drawn objects, one delivers drawn
/// objects only.
/// </remarks>
public sealed record TvStudyResult(
    string PineId,
    string PineVersion,
    string Description,
    IReadOnlyList<string> PlotNames,
    IReadOnlyList<TvStudyBar> Bars,
    IReadOnlyList<TvPriceLevel> Levels,
    IReadOnlyList<TvCandle> Candles);

/// <summary>
/// The compiled form of a Pine script plus the metadata needed to drive it.
/// </summary>
/// <param name="PineId">The script id as TradingView spells it.</param>
/// <param name="Version">The resolved version - "last" is replaced by the concrete one.</param>
/// <param name="Description">Human readable name.</param>
/// <param name="CompiledCode">The "ilTemplate" that goes into the create_study "text" field.</param>
/// <param name="Inputs">The script's inputs in declaration order.</param>
/// <param name="PlotNames">Plot titles by position, so column i of a study row can be named.</param>
public sealed record PineScriptMetadata(
    string PineId,
    string Version,
    string Description,
    string CompiledCode,
    IReadOnlyList<PineInput> Inputs,
    IReadOnlyList<string> PlotNames);

/// <summary>One declared input of a Pine script.</summary>
/// <param name="Id">The id used on the wire, e.g. "in_0".</param>
/// <param name="Name">The display name, e.g. "Welle anzeigen".</param>
/// <param name="Type">TradingView's input type: integer, float, bool, source, resolution, text, color, symbol.</param>
/// <param name="DefaultValue">The script's own default.</param>
public sealed record PineInput(string Id, string Name, string Type, object? DefaultValue);

/// <summary>Thrown when TradingView refuses a request in a way that retrying will not fix.</summary>
public class TradingViewException : Exception
{
    public TradingViewException(string message) : base(message) { }
    public TradingViewException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Thrown when the recorded session is gone or the account has no access to a script. Both look identical
/// from the outside (the Pine Facade answers 404 either way), so the message names both possibilities.
/// </summary>
public class TradingViewAccessDeniedException : TradingViewException
{
    public TradingViewAccessDeniedException(string pineId)
        : base($"TradingView denied access to script '{pineId}'. Either this account has no access to it, "
               + "or the recorded session has expired - re-run the Playwright recorder to refresh it.")
    {
    }
}
