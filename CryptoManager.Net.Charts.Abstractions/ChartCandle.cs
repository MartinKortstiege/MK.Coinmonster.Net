namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>One OHLCV candle as the chart and the indicator math see it. Lives in CryptoManager.Net.Charts.Abstractions
/// (no UI) since I1; CryptoManager.Net.Charts forwards it, so its full name and every user stay the same.</summary>
public record ChartCandle(DateTime OpenTime, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume);
