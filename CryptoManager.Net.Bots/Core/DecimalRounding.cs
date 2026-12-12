namespace CryptoManager.Net.Bots.Core;

public enum PriceRounding
{
    Down,
    Up
}

/// <summary>
/// Step rounding for prices (tick size) and quantities (quantity step). Which direction applies where is part of the
/// binding calculation core (ARCHITEKTUR §5):
/// <list type="bullet">
/// <item>Quantities: always down (never spend more margin than configured - decided 2026-10-23).</item>
/// <item>Averaging-order prices: away from the market (Long down, Short up).</item>
/// <item>Take-profit prices: Long up, Short down (never below the configured profit).</item>
/// <item>Stop-loss prices: towards the entry (Long up, Short down).</item>
/// </list>
/// A step of 0 or less means "unknown" and returns the value unchanged.
/// </summary>
public static class DecimalRounding
{
    public static decimal FloorToStep(decimal value, decimal step)
        => step <= 0 ? value : Math.Floor(value / step) * step;

    public static decimal CeilToStep(decimal value, decimal step)
        => step <= 0 ? value : Math.Ceiling(value / step) * step;

    public static decimal RoundPrice(decimal price, decimal tickSize, PriceRounding rounding)
        => rounding == PriceRounding.Down ? FloorToStep(price, tickSize) : CeilToStep(price, tickSize);
}
