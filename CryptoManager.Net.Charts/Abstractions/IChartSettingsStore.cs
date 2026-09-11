namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>What TradingChartPage persists across sessions - the selected coin/timeframe and every display
/// toggle (DEMA/VWAP/MACD/RSI/Checks/chart type). Pane sizes aren't captured separately: they're already a
/// deterministic function of "which panes are visible" (see TradingChartPage.ApplyProportionalPaneHeightsAsync),
/// so restoring these settings reproduces the same proportional split automatically - there's no independent
/// pane-size state to store.</summary>
public record ChartSettingsSnapshot(string? Symbol, TimeSpan Interval, ChartDisplaySettings Settings);

/// <summary>
/// Optional capability - inject as <c>IChartSettingsStore?</c> in the host app's DI container. When not
/// registered, TradingChartPage just falls back to <see cref="TradingChartPage.InitialSymbol"/> and
/// ChartDisplaySettings' own defaults every time, exactly like before this existed.
/// </summary>
public interface IChartSettingsStore
{
    /// <summary>Returns null if nothing has been saved yet.</summary>
    Task<ChartSettingsSnapshot?> LoadAsync();

    Task SaveAsync(ChartSettingsSnapshot snapshot);
}
