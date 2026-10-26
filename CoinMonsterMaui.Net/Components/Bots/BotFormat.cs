using System.Globalization;

namespace CoinMonsterMaui.Net.Components.Bots
{
    /// <summary>de-CH display formatting for the bot panel (story DCA-5, AK 6) - "1’234.56", never a decimal comma.</summary>
    public static class BotFormat
    {
        public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("de-CH");

        public static string Money(decimal value) => value.ToString("N2", Culture);

        public static string Percent(decimal value) => value.ToString("0.##", Culture);

        public static string Quantity(decimal value) => value.ToString("0.########", Culture);

        /// <summary>Signed with an explicit "+" - for profits.</summary>
        public static string SignedMoney(decimal value) => value.ToString("+#,##0.00;−#,##0.00;0.00", Culture);

        public static string SignedPercent(decimal value) => value.ToString("+0.##;−0.##;0", Culture) + " %";

        /// <summary>"2 T 4 h", "3 h 12 min", "45 min".</summary>
        public static string Duration(TimeSpan value) => value.TotalDays >= 1
            ? $"{(int)value.TotalDays} T {value.Hours} h"
            : value.TotalHours >= 1 ? $"{(int)value.TotalHours} h {value.Minutes} min" : $"{Math.Max(0, (int)value.TotalMinutes)} min";

        // All bot times are UTC, like the chart's time axis and the backtest periods (decided 2026-10-25) - list columns
        // say "(UTC)" in their header, free text uses TimeUtc.

        /// <summary>"24.10.2026 14:05" (UTC); "–" for no time (a stored run without data has no period).</summary>
        public static string Time(DateTime utc) => utc == default ? "–" : utc.ToString("dd.MM.yyyy HH:mm", Culture);

        public static string Date(DateTime utc) => utc == default ? "–" : utc.ToString("dd.MM.yyyy", Culture);

        /// <summary>"24.10.2026 12:05 UTC" - in running text, where no column header says it.</summary>
        public static string TimeUtc(DateTime utc) => utc == default ? "–" : Time(utc) + " UTC";

        /// <summary>A backtest's [from, to) like the footer shows it (UTC): "01.10.–24.10.2026" for whole days,
        /// "25.09. 14:00–03.10.2026 18:00 UTC" for a period picked on chart candles; "–" without a period.</summary>
        public static string Period(DateTime fromUtc, DateTime toUtc)
            => fromUtc == default || toUtc <= fromUtc ? "–" : Services.Bots.BacktestPeriod.Between(fromUtc, toUtc).Label;

        /// <summary>Where a run's prices and its rules came from: "Kurse: Binance BTCUSDT (Archiv) · Regeln/Gebühren: Bybit"
        /// (D2), "Kurse und Regeln: Bitget" for runs from before (their data was the configuration's exchange).</summary>
        public static string DataSource(Data.StoredBacktestRun run, CryptoManager.Net.Bots.Backtesting.BacktestResult result)
        {
            var (dataKey, dataSymbol) = Services.Bots.BacktestService.DataSourceOf(run, result);
            var archiveExchange = Data.BacktestDataStore.ArchiveExchangeOf(dataKey);
            if (archiveExchange == null && string.Equals(dataKey, run.Config.Exchange, StringComparison.OrdinalIgnoreCase))
            {
                return $"Kurse und Regeln: {run.Config.Exchange}";
            }

            var prices = archiveExchange == null ? $"{dataKey} {dataSymbol}" : $"{archiveExchange} {dataSymbol} (Archiv)";
            return $"Kurse: {prices} · Regeln/Gebühren: {run.Config.Exchange}";
        }

        /// <summary>"Liquidation am Mark-Preis" (D3, every new run) or "Liquidation am Last-Preis" (runs from before).</summary>
        public static string LiquidationTrigger(CryptoManager.Net.Bots.Backtesting.BacktestSettings settings)
            => settings.LiquidationTrigger == CryptoManager.Net.Bots.Backtesting.LiquidationTrigger.MarkPrice
                ? "Liquidation am Mark-Preis"
                : "Liquidation am Last-Preis";

        /// <summary>A price with as many decimals as the symbol's tick size has.</summary>
        public static string Price(decimal value, decimal tickSize) => value.ToString("N" + Decimals(tickSize), Culture);

        public static int Decimals(decimal step)
        {
            if (step <= 0)
            {
                return 2;
            }

            // Dividing by 1.000… drops trailing zeros (0.10 -> 0.1); the scale is then the number of decimals.
            var normalized = step / 1.000000000000000000000000000000000m;
            return (decimal.GetBits(normalized)[3] >> 16) & 0xFF;
        }
    }
}
