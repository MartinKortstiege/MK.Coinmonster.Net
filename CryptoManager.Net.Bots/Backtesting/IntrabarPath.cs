namespace CryptoManager.Net.Bots.Backtesting;

/// <summary>
/// The assumed price path inside one OHLC candle (ARCHITEKTUR §7.2, decision E5): Open → first extreme → second
/// extreme → Close, i.e. three straight segments. 1m OHLC data cannot tell whether the high or the low came first,
/// so this is an explicit, documented model - and candles where it matters are counted as "ambiguous".
/// A struct with four fields: no allocation per candle.
/// </summary>
public readonly record struct IntrabarPath(decimal Open, decimal First, decimal Second, decimal Close)
{
    /// <param name="positionSign">+1 long, −1 short, 0 flat - only used by <see cref="IntrabarModel.Pessimistic"/>.</param>
    public static IntrabarPath Create(decimal open, decimal high, decimal low, decimal close, IntrabarModel model, int positionSign)
        => Ordered(open, high, low, close, HighFirst(open, high, low, model, positionSign));

    /// <summary>Whether the model puts the high before the low.</summary>
    public static bool HighFirst(decimal open, decimal high, decimal low, IntrabarModel model, int positionSign)
        => model == IntrabarModel.Pessimistic && positionSign != 0
            ? positionSign < 0 // short: the high hurts first; long: the low hurts first
            : high - open < open - low; // TradingView: the extreme closer to the open comes first (tie: low first)

    /// <summary>The path with a given order of the extremes - the mark price path (D3) takes the order of the candle's
    /// own path, so both move up and down at the same time.</summary>
    public static IntrabarPath Ordered(decimal open, decimal high, decimal low, decimal close, bool highFirst)
        => highFirst ? new IntrabarPath(open, high, low, close) : new IntrabarPath(open, low, high, close);
}
