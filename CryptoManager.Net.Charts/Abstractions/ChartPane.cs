namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// Which pane of the main chart an <see cref="IndicatorSeries"/> belongs to. Overlay draws directly on the
/// candle pane (e.g. a moving average); Macd/Rsi are their own native lightweight-charts panes stacked
/// below the candles - see TradingChartPage's pane setup, ported from ChartV4's InitMainChartAsync.
/// </summary>
/// <remarks>
/// The values are identities, not positions: TradingChartPage shows the panes in its own display order
/// (candles, MACD, RSI, TradingView, Checks) and maps each to whatever lightweight-charts pane index it
/// currently has - a pane only exists while at least one of its series is visible, so indices shift.
/// </remarks>
public enum ChartPane
{
    Overlay = 0,
    Macd = 1,
    Rsi = 2,
    Checks = 3,
    TradingView = 4
}
