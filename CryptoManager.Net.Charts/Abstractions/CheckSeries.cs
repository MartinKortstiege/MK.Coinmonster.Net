namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// One row of the check-scatter pane. Value follows the CryptoSeeker convention: 1 = pass (green), -1 =
/// fail (red), -99 = error (black), 0/other = unknown (grey) - see ChartV4's GetColorForCheck.
/// </summary>
public record CheckSeries(string DisplayName, IReadOnlyList<(DateTime Time, int Value)> Points);
