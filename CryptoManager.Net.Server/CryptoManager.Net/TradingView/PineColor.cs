using System.Globalization;

namespace CryptoManager.Net.TradingView;

/// <summary>
/// Converts the colour defaults a Pine script declares into the packed form TradingView expects on the wire.
/// </summary>
/// <remarks>
/// The Pine Facade reports colour defaults as CSS text ("#ff1744", "rgba(0,230,119,0.85)"), but create_study
/// only accepts a packed 32 bit ARGB number. Sending the text straight through makes TradingView answer with
/// <c>NumberFormatException: For input string: "rgba(255,23,68,0.85)"</c> and the study never starts.
///
/// Verified against a recording of the real chart: the Wellenanker's default <c>rgba(0,230,119,0.85)</c>
/// travels as <c>3648513536</c> = 0xD900E677, i.e. alpha 0xD9 (217 = 0.85 × 255), red 0x00, green 0xE6
/// (230), blue 0x77 (119).
/// </remarks>
internal static class PineColor
{
    /// <summary>
    /// Packs a CSS colour into ARGB. Returns null when the text is not a colour this understands, so the
    /// caller can decide whether to drop the input or pass it on untouched.
    /// </summary>
    public static long? ToArgb(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var text = value.Trim();

        // Already packed - some scripts declare their defaults numerically.
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var packed))
            return packed;

        if (text.StartsWith('#'))
            return FromHex(text[1..]);

        if (text.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
            return FromRgbFunction(text);

        return null;
    }

    private static long? FromHex(string hex)
    {
        // #rgb shorthand doubles every digit.
        if (hex.Length == 3)
            hex = string.Concat(hex.Select(c => new string(c, 2)));

        if (hex.Length == 6)
            hex = "FF" + hex;   // no alpha declared means fully opaque

        // #rrggbbaa puts alpha last, while the wire format wants it first.
        else if (hex.Length == 8)
            hex = hex[6..] + hex[..6];

        else
            return null;

        return long.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var packed)
            ? packed
            : null;
    }

    private static long? FromRgbFunction(string text)
    {
        var open = text.IndexOf('(');
        var close = text.LastIndexOf(')');
        if (open < 0 || close <= open)
            return null;

        var parts = text[(open + 1)..close].Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length is < 3 or > 4)
            return null;

        if (!TryReadChannel(parts[0], out var red)
            || !TryReadChannel(parts[1], out var green)
            || !TryReadChannel(parts[2], out var blue))
            return null;

        // The alpha channel is a 0..1 fraction in CSS but a byte on the wire.
        var alpha = 255L;
        if (parts.Length == 4)
        {
            if (!double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var fraction))
                return null;

            alpha = (long)Math.Round(Math.Clamp(fraction, 0d, 1d) * 255d);
        }

        return (alpha << 24) | (red << 16) | (green << 8) | blue;
    }

    private static bool TryReadChannel(string text, out long value)
    {
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            value = Math.Clamp(value, 0, 255);
            return true;
        }

        value = 0;
        return false;
    }
}
