using System.Globalization;

namespace CryptoManager.Net.Bots.Core;

/// <summary>
/// Scale-independent decimal handling. A decimal carries its scale (80800.0m ≠ 80800m as text), and JSON round
/// trips normalize it - so anything that turns decimals into TEXT (canonical JSON, journal messages, decision data)
/// must normalize first, or a bot restored from a snapshot would write different journal text than one that never
/// restarted (caught by scenario check S17).
/// </summary>
public static class DecimalText
{
    /// <summary>Strips trailing zeros without changing the value (1.2300m → 1.23m).</summary>
    public static decimal Normalize(decimal value) => value / 1.0000000000000000000000000000m;

    /// <summary>Invariant text of the normalized value.</summary>
    public static string Format(decimal value) => Normalize(value).ToString(CultureInfo.InvariantCulture);
}
