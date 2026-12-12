namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// One togglable row in ChartToolbar's "Indikatoren" menu - Group is just a display heading
/// ("RSI", "MACD", "VWAP", "DEMA", "Checks") the menu nests entries under, derived from the series
/// key's naming convention (see TradingChartPage.GroupLabelFor), not a separate concept the provider
/// declares.
/// </summary>
public record IndicatorMenuEntry(string Key, string DisplayName, string Group);
