namespace CryptoManager.Net.Charts.Components;

/// <summary>
/// Shared number formatting for anything showing a raw price/quantity next to a WatchlistItem - originally
/// WatchlistPanel's own private helper, extracted so SymbolInfoPanel renders the exact same price for the
/// exact same coin instead of two independently-tuned formatters silently drifting apart.
/// </summary>
public static class PriceFormat
{
    /// <summary>
    /// TradingView-style watchlist: bigger, integer-ish prices (BTC, ETH, ...) need only 2 decimals, while a
    /// sub-1 altcoin needs several more just to show any meaningful precision at all - a single fixed decimal
    /// count for every row either truncated small prices to 0.00 or padded large ones with meaningless
    /// trailing digits. There's no per-symbol tick-size metadata available here to match an exchange's exact
    /// precision, so this is a magnitude-based approximation instead - "reasonable", not an exact replica.
    /// </summary>
    public static string Price(decimal value)
    {
        var decimals = Math.Abs(value) switch
        {
            >= 100m => 2,
            >= 0.1m => 4,
            >= 0.01m => 5,
            >= 0.0001m => 6,
            _ => 8,
        };

        return value.ToString("N" + decimals);
    }

    /// <summary>Abbreviates a large quantity (24h volume, market cap, ...) the way trading UIs commonly do -
    /// "22.75M" rather than "22750000".</summary>
    public static string Compact(decimal value)
    {
        var abs = Math.Abs(value);
        return abs switch
        {
            >= 1_000_000_000m => (value / 1_000_000_000m).ToString("0.##") + "B",
            >= 1_000_000m => (value / 1_000_000m).ToString("0.##") + "M",
            >= 1_000m => (value / 1_000m).ToString("0.##") + "K",
            _ => value.ToString("0.##"),
        };
    }
}
