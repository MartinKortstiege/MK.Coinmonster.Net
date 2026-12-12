namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// Optional companion to <see cref="IIndicatorDataProvider"/> - implement it when some indicators need
/// slower background work before they're correct (e.g. a period-anchored VWAP that needs history reaching
/// back to the true calendar start, fetched separately from the fast display-interval candle window) and
/// want to surface that as a status message plus trigger a refresh once ready, instead of either blocking
/// GetIndicatorsAsync until everything is perfectly accurate or showing a value that's silently wrong in
/// the meantime. When not implemented, TradingChartPage just shows whatever GetIndicatorsAsync/
/// GetChecksAsync return immediately, exactly like before this existed.
/// </summary>
public interface IIndicatorBackgroundStatus
{
    /// <summary>Raised whenever the current status text changes - null/empty means nothing in progress
    /// (TradingChartPage hides its status bar in that case).</summary>
    event Action<string?>? StatusChanged;

    /// <summary>Raised once previously-incomplete data has finished computing - TradingChartPage reacts by
    /// re-pulling GetIndicatorsAsync/GetChecksAsync and refreshing the chart.</summary>
    event Action? DataReady;
}
