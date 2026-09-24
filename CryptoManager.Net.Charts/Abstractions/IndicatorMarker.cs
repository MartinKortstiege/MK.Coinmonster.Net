namespace CryptoManager.Net.Charts.Abstractions;

/// <summary>
/// A single signal point drawn at an exact value (not above/below the candle) on its series' pane -
/// e.g. a TradingView script's plotshape() dots. <see cref="Size"/> is relative to lightweight-charts' own
/// default marker size (1.0).
/// </summary>
public record IndicatorMarker(DateTime Time, double Value, string ColorHex, IndicatorMarkerShape Shape, double Size);

public enum IndicatorMarkerShape
{
    Circle,
    Square,
    ArrowUp,
    ArrowDown
}
