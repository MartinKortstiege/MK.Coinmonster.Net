namespace CryptoManager.Net.Charts.Abstractions;

public record ChartCandle(DateTime OpenTime, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume);
