using Microsoft.JSInterop;

namespace CryptoManager.Net.UI
{
    // Click-to-open-chart / right-click-to-open-exchange for a symbol cell, shared across the tables that
    // opted into it (see the CopytradingPositionsPage/SignalPositionsPage family - not every table, some
    // already use a row click for something else). Opens into a reused, named browser tab per purpose
    // (TradingView vs. a specific exchange) instead of "_blank", so a user who's already logged in to
    // TradingView or the exchange in that tab stays logged in instead of getting a fresh, unauthenticated tab.
    public static class ExternalTradingLinks
    {
        // Same "EXCHANGE:BASEQUOTE" format ChartComponent/CompactSymbolComponent already use for the embedded
        // TradingView widget - reused here so the two stay consistent.
        public static string TradingViewUrl(string exchange, string symbol)
            => $"https://www.tradingview.com/chart/?symbol={Uri.EscapeDataString(exchange.ToUpperInvariant() + ":" + symbol)}";

        // Only the 3 exchanges this app is actually configured for (see FuturesPortfolioPanel's exchange
        // color map) - "Simulator" and anything unrecognized has no real trading page to link to.
        // Bitunix's URL is a best-effort guess (unverified against the live site) - Bybit/Bitget are known-good.
        public static string? ExchangeUrl(string exchange, string symbol) => exchange.ToLowerInvariant() switch
        {
            "bybit" => $"https://www.bybit.com/trade/usdt/{symbol}",
            "bitget" => $"https://www.bitget.com/futures/usdt/{symbol}",
            "bitunix" => $"https://www.bitunix.com/contract-trade/{symbol}",
            _ => null
        };

        public static async Task OpenTradingViewAsync(IJSRuntime js, string exchange, string symbol)
            => await js.InvokeVoidAsync("externalLinks.open", TradingViewUrl(exchange, symbol), "tradingview_chart");

        public static async Task OpenExchangeAsync(IJSRuntime js, string exchange, string symbol)
        {
            var url = ExchangeUrl(exchange, symbol);
            if (url == null)
                return;

            await js.InvokeVoidAsync("externalLinks.open", url, $"exchange_{exchange.ToLowerInvariant()}");
        }
    }
}
