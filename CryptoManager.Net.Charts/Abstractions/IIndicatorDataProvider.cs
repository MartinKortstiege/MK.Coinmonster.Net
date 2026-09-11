namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// Optional capability - inject as <c>IIndicatorDataProvider?</c> in the host app's DI container. When not
/// registered, TradingChartPage hides the MACD/RSI/Check panes and the Heikin-Ashi chart-type option
/// entirely rather than showing empty/broken UI for them. Only CryptoSeeker.Net implements this today
/// (its NetTrader.Indicator pipeline); CryptoManager.Net.UI has no equivalent indicator computation yet.
/// </summary>
public interface IIndicatorDataProvider
{
    Task<IReadOnlyList<IndicatorSeries>> GetIndicatorsAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles);

    Task<IReadOnlyList<CheckSeries>> GetChecksAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles);

    /// <summary>Returns null if Heikin-Ashi candles aren't available for this symbol/interval.</summary>
    Task<IReadOnlyList<ChartCandle>?> GetHeikinAshiAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles);
}
