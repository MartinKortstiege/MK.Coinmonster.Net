using System.Globalization;
using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Market;

/// <summary>The newest hour both exchanges have and how their closes relate (candidate / reference).</summary>
public readonly record struct PriceUnitComparison(DateTime OpenTime, decimal Close, decimal ReferenceClose, decimal Ratio);

/// <summary>
/// Pure rules for D2 (decided 2026-10-26, ARCHITEKTUR §12.1a): backtest candles always come from Binance's archive,
/// whatever exchange the bot will trade on - so the configuration's perpetual needs its Binance counterpart, and that
/// counterpart must quote the same thing in the same unit.
/// </summary>
/// <remarks>
/// <para>Counterpart = same base and quote asset (<see cref="PerpSymbolResolver.Find"/>). Contracts with a multiplier
/// prefix (1000PEPE, 1000000MOG, …) differ between exchanges - Bitget PEPEUSDT vs. Binance 1000PEPEUSDT is a different
/// price unit, so it is NOT mapped; <see cref="FindPrefixedVariant"/> only names it in the error message.</para>
/// <para>Same ticker is not proof of the same coin or unit: the price check compares the newest common hourly close of
/// both exchanges (measured 2026-09: BTC closes differ by ~0.005 %, altcoins by about one tick, single wicks by up to
/// 0.85 %) - beyond <see cref="Tolerance"/> the backtest is refused.</para>
/// </remarks>
public static class BacktestDataSourceMapping
{
    /// <summary>Largest accepted relative difference of the two closes.</summary>
    public const decimal Tolerance = 0.02m;

    /// <summary>The counterpart of <paramref name="symbol"/> among <paramref name="archiveSymbols"/>, or null.</summary>
    public static PerpSymbolInfo? FindCounterpart(PerpSymbolInfo symbol, IReadOnlyList<PerpSymbolInfo> archiveSymbols)
        => PerpSymbolResolver.Find(archiveSymbols, symbol.BaseAsset, symbol.QuoteAsset);

    /// <summary>A contract of the same coin with another multiplier ("1000PEPE" for "PEPE" and vice versa) - only for
    /// the message, never used as data source.</summary>
    public static PerpSymbolInfo? FindPrefixedVariant(PerpSymbolInfo symbol, IReadOnlyList<PerpSymbolInfo> archiveSymbols)
    {
        var coin = StripMultiplier(symbol.BaseAsset);
        return archiveSymbols
            .Where(s => string.Equals(s.QuoteAsset, symbol.QuoteAsset, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(s.BaseAsset, symbol.BaseAsset, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(StripMultiplier(s.BaseAsset), coin, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.Symbol, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>German reason why there is no usable counterpart.</summary>
    public static string NoCounterpartMessage(PerpSymbolInfo symbol, string archiveExchange, PerpSymbolInfo? prefixedVariant) => prefixedVariant == null
        ? $"{symbol.Symbol} gibt es nicht als {archiveExchange}-Perpetual – Backtest nicht möglich (Backtest-Kerzen kommen aus dem {archiveExchange}-Archiv)."
        : $"{symbol.Symbol} gibt es auf {archiveExchange} nur als {prefixedVariant.Symbol} (anderer Preis-Faktor) – Backtest nicht möglich.";

    /// <summary>The newest open time both series have, with the ratio of their closes; null when they share none.</summary>
    public static PriceUnitComparison? Compare(IReadOnlyList<Candle> candidate, IReadOnlyList<Candle> reference)
    {
        var referenceByTime = new Dictionary<DateTime, decimal>();
        foreach (var candle in reference)
        {
            referenceByTime[candle.OpenTime] = candle.Close;
        }

        foreach (var candle in candidate.OrderByDescending(c => c.OpenTime))
        {
            if (referenceByTime.TryGetValue(candle.OpenTime, out var referenceClose) && referenceClose > 0)
            {
                return new PriceUnitComparison(candle.OpenTime, candle.Close, referenceClose, candle.Close / referenceClose);
            }
        }

        return null;
    }

    public static bool IsSameUnit(PriceUnitComparison comparison) => Math.Abs(comparison.Ratio - 1m) <= Tolerance;

    /// <summary>German reason for a price mismatch ("Faktor 1000" for a prefix contract).</summary>
    public static string UnitMismatchMessage(PerpSymbolInfo symbol, PerpSymbolInfo counterpart, PriceUnitComparison comparison)
    {
        var culture = CultureInfo.GetCultureInfo("de-CH");
        return string.Create(culture,
            $"Die Preise von {symbol.Exchange} {symbol.Symbol} ({DecimalText.Normalize(comparison.Close)}) und {counterpart.Exchange} {counterpart.Symbol} " +
            $"({DecimalText.Normalize(comparison.ReferenceClose)}, {comparison.OpenTime:dd.MM.yyyy HH:mm} UTC) passen nicht zusammen " +
            $"(Faktor {comparison.Ratio:0.####}) – anderer Kontrakt oder andere Preis-Einheit, Backtest nicht möglich.");
    }

    /// <summary>"1000PEPE" → "PEPE", "1000000MOG" → "MOG", "1MBABYDOGE" → "BABYDOGE"; anything else unchanged
    /// ("1INCH" is a coin, not a multiplier - a multiplier is at least 1000).</summary>
    private static string StripMultiplier(string baseAsset)
    {
        var digits = 0;
        while (digits < baseAsset.Length && char.IsAsciiDigit(baseAsset[digits]))
        {
            digits++;
        }

        if (digits >= 4 && digits < baseAsset.Length && baseAsset[0] == '1' && baseAsset[1..digits].All(c => c == '0'))
        {
            return baseAsset[digits..];
        }

        return baseAsset.Length > 2 && baseAsset.StartsWith("1M", StringComparison.Ordinal) && char.IsAsciiLetterUpper(baseAsset[2])
            ? baseAsset[2..]
            : baseAsset;
    }
}
