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

        /// <summary>The averaging condition's mode as in the panel (I3).</summary>
        public static string AveragingConditionMode(CryptoManager.Net.Bots.Dca.AveragingConditionMode mode)
            => mode == CryptoManager.Net.Bots.Dca.AveragingConditionMode.MarketAfterLevel ? "Markt nach Level" : "im Buch, solange erfüllt";

        /// <summary>"Gebühren der Börse (Maker 0.02 %, Taker 0.055 %) · Slippage 2 bps · Funding historisch · Kontokapital … ·
        /// Intrabar TradingView-Heuristik · Liquidation am Mark-Preis" - the assumptions of a run.</summary>
        /// <param name="effectiveRules">The rules after the settings' fee overrides (<c>BacktestRunner.EffectiveRules</c>).</param>
        public static string Assumptions(CryptoManager.Net.Bots.Backtesting.BacktestSettings s, CryptoManager.Net.Bots.Core.SymbolTradingRules effectiveRules,
            CryptoManager.Net.Bots.Dca.DcaBotConfig config)
        {
            var feeSource = s.MakerFeeRate == null && s.TakerFeeRate == null ? "der Börse" : "angepasst";
            var fees = $"Gebühren {feeSource} (Maker {FeePercent(effectiveRules.MakerFeeRate)} %, Taker {FeePercent(effectiveRules.TakerFeeRate)} %)";
            var funding = s.FundingMode switch
            {
                CryptoManager.Net.Bots.Backtesting.FundingMode.Historical => "Funding historisch",
                CryptoManager.Net.Bots.Backtesting.FundingMode.Constant => $"Funding konstant {FeePercent(s.ConstantFundingRate)} % je 8 h",
                _ => "ohne Funding"
            };
            var equity = config.MarginMode == CryptoManager.Net.Bots.Core.MarginMode.Cross
                ? $" · Kontokapital {(s.AccountEquity is { } e ? $"{Money(e)} USDT" : "= anfängliche Marge")}"
                : string.Empty;
            var intrabar = s.IntrabarModel == CryptoManager.Net.Bots.Backtesting.IntrabarModel.Pessimistic ? "Intrabar pessimistisch" : "Intrabar TradingView-Heuristik";
            return $"{fees} · Slippage {Percent(s.SlippageBps)} bps · {funding}{equity} · {intrabar} · {LiquidationTrigger(s)}";
        }

        private static string FeePercent(decimal fraction) => (fraction * 100).ToString("0.####", Culture);

        /// <summary>"ca. 40 s", "ca. 4 min", "1 h 20 min" - remaining or estimated durations.</summary>
        public static string Approximate(TimeSpan value) => value.TotalSeconds < 60
            ? $"ca. {Math.Max(1, (int)Math.Ceiling(value.TotalSeconds))} s"
            : value.TotalMinutes < 60 ? $"ca. {Math.Max(1, (int)Math.Round(value.TotalMinutes))} min" : $"ca. {(int)value.TotalHours} h {value.Minutes} min";

        /// <summary>"ca. 3–10 min", "ca. 20 s–1 min" - an estimate between two durations.</summary>
        public static string ApproximateRange(TimeSpan min, TimeSpan max)
        {
            var low = Approximate(min)[4..];
            var high = Approximate(max)[4..];
            if (low == high)
            {
                return "ca. " + high;
            }

            // Same unit: "3–10 min" instead of "3 min–10 min".
            var lowUnit = low.LastIndexOf(' ');
            return lowUnit > 0 && !low.Contains('h') && high.EndsWith(low[lowUnit..], StringComparison.Ordinal)
                ? $"ca. {low[..lowUnit]}–{high}"
                : $"ca. {low}–{high}";
        }

        /// <summary>"1 min 05 s", "42 s" - elapsed durations.</summary>
        public static string Elapsed(TimeSpan value) => value.TotalHours >= 1
            ? $"{(int)value.TotalHours} h {value.Minutes:00} min"
            : value.TotalMinutes >= 1 ? $"{(int)value.TotalMinutes} min {value.Seconds:00} s" : $"{(int)value.TotalSeconds} s";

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
