namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>The candle a context menu was opened on (right click into the chart). Times are UTC, as on the chart's
/// time axis.</summary>
/// <param name="CloseTime"><see cref="OpenTime"/> + <see cref="Interval"/> - the exclusive end of the candle.</param>
public sealed record ChartCandleContext(string Symbol, TimeSpan Interval, DateTime OpenTime, DateTime CloseTime);

/// <summary>One entry of <c>TradingChartPage.CandleContextMenu</c> - the host decides what a candle's menu offers
/// (e.g. the DCA-bot page: "Bot Startzeitpunkt festlegen").</summary>
/// <param name="Icon">A MudBlazor icon (<c>Icons.Material.…</c>), or null.</param>
public sealed record ChartContextMenuItem(string Text, string? Icon, Func<ChartCandleContext, Task> Selected);
