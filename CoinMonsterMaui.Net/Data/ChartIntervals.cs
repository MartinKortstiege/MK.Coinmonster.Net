namespace CoinMonsterMaui.Net.Data
{
    /// <summary>
    /// The single canonical mapping between a chart interval and the server's kline interval string /
    /// AppConfiguration's per-interval cache-size config key. Previously duplicated (once in
    /// AppChartDataProvider for the server call, implicitly needed again in CandleCache to resolve a
    /// configured per-interval cache limit) - centralized here so the two can't silently drift apart.
    /// </summary>
    public static class ChartIntervals
    {
        public static readonly IReadOnlyDictionary<TimeSpan, string> Strings = new Dictionary<TimeSpan, string>
        {
            [TimeSpan.FromMinutes(1)] = "1m",
            [TimeSpan.FromMinutes(5)] = "5m",
            [TimeSpan.FromMinutes(15)] = "15m",
            [TimeSpan.FromMinutes(30)] = "30m",
            [TimeSpan.FromHours(1)] = "1h",
            [TimeSpan.FromHours(4)] = "4h",
            [TimeSpan.FromDays(1)] = "1d",
        };

        public static readonly IReadOnlyDictionary<int, string> MinutesToKey =
            Strings.ToDictionary(x => (int)x.Key.TotalMinutes, x => x.Value);
    }
}
