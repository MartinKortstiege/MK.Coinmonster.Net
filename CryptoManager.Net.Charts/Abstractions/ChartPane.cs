namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// Which pane of the main chart an <see cref="IndicatorSeries"/> belongs to. Overlay draws directly on the
/// candle pane (e.g. a moving average); Macd/Rsi are their own native lightweight-charts panes stacked
/// below the candles - see TradingChartPage's pane setup, ported from ChartV4's InitMainChartAsync.
/// </summary>
public enum ChartPane
{
    Overlay = 0,
    Macd = 1,
    Rsi = 2,
    Checks = 3
}
