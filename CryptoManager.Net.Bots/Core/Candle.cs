namespace CryptoManager.Net.Bots.Core;

/// <summary>
/// One OHLCV candle, as used by the bot engine and the backtester. Deliberately the library's own type rather than
/// CryptoManager.Net.Charts' <c>ChartCandle</c>: referencing Charts would drag a Blazor/Razor UI library into the
/// server (decision E2). Hosts convert their candle types with a one-line adapter.
/// </summary>
/// <param name="OpenTime">Candle open time, always UTC.</param>
public readonly record struct Candle(DateTime OpenTime, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume);
