namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// The one hard dependency every host of <c>TradingChartPage</c> must implement: historical candles and a
/// live last-price stream for a symbol. Everything else (indicators/checks/Heikin-Ashi) is optional - see
/// <see cref="IIndicatorDataProvider"/>.
/// </summary>
public interface IChartDataProvider
{
    Task<IReadOnlyList<ChartCandle>> GetCandlesAsync(string symbol, TimeSpan interval, DateTime start, CancellationToken ct = default);

    /// <summary>
    /// Manual "reload this range from the server" request (the chart's refresh button) - implementations
    /// that cache candles locally must discard whatever they have for (symbol, interval) from
    /// <paramref name="fromInclusive"/> onward here, so the GetCandlesAsync call TradingChartPage makes
    /// right after this one re-fetches from the server instead of just handing back the same (possibly
    /// stale/wrong) cached rows again. Defaults to a no-op: a provider with nothing cached locally (e.g.
    /// CryptoManager.Net.UI's, which always talks to the server directly) has nothing to discard.
    /// </summary>
    Task RefreshAsync(string symbol, TimeSpan interval, DateTime fromInclusive) => Task.CompletedTask;

    /// <summary>
    /// Subscribes to a live last-price stream for <paramref name="symbol"/>. Dispose the returned handle to
    /// unsubscribe - callers (TradingChartPage) always dispose the previous subscription before starting a
    /// new one on symbol/interval change, and on their own disposal.
    /// </summary>
    Task<IDisposable> SubscribeLiveTickerAsync(string symbol, Action<decimal> onLastPrice);
}
