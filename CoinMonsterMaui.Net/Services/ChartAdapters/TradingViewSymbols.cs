namespace CoinMonsterMaui.Net.Services.ChartAdapters
{
    /// <summary>
    /// Maps this app's symbol ids (the server's composite "Binance-BTC-USDT") to TradingView's
    /// "EXCHANGE:BASEQUOTE" form ("BINANCE:BTCUSDT"), which is what the server's TradingView bridge expects.
    /// </summary>
    public static class TradingViewSymbols
    {
        /// <summary>Exchange names as the server reports them -> TradingView's own exchange prefix, where the
        /// two differ or TradingView lists the exchange at all.</summary>
        private static readonly Dictionary<string, string> ExchangePrefixes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Binance"] = "BINANCE",
            ["Bybit"] = "BYBIT",
            ["Bitget"] = "BITGET",
            ["OKX"] = "OKX",
            ["Kucoin"] = "KUCOIN",
            ["GateIo"] = "GATEIO",
            ["Mexc"] = "MEXC",
            ["HTX"] = "HTX",
            ["Coinbase"] = "COINBASE",
            ["Kraken"] = "KRAKEN",
            ["BingX"] = "BINGX",
            ["CoinEx"] = "COINEX",
            ["BitMart"] = "BITMART",
            ["Bitfinex"] = "BITFINEX",
            ["CryptoCom"] = "CRYPTOCOM",
            ["WhiteBit"] = "WHITEBIT",
        };

        /// <summary>
        /// Exchanges TradingView doesn't carry (e.g. Bitunix) fall back to Binance's pair of the same name -
        /// for a mainstream USDT pair the indicator shape is effectively identical, and showing it beats
        /// showing nothing. Ids that are already qualified ("BINANCE:BTCUSDT") pass through, a bare pair
        /// ("BTCUSDT") is taken as Binance's.
        /// </summary>
        public static string ToTradingViewSymbol(string symbol)
        {
            if (symbol.Contains(':'))
            {
                return symbol;
            }

            var parts = symbol.Split('-');
            if (parts.Length < 3)
            {
                return $"BINANCE:{symbol}";
            }

            var prefix = ExchangePrefixes.GetValueOrDefault(parts[0], "BINANCE");
            return $"{prefix}:{string.Concat(parts[1..])}";
        }
    }
}
