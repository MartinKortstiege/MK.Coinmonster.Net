namespace CryptoManager.Net.Bots.Core;

public enum TradeDirection
{
    Long,
    Short
}

public enum MarginMode
{
    Cross,
    Isolated
}

public static class TradeDirectionExtensions
{
    /// <summary>+1 for Long, -1 for Short - the <c>dir</c> factor used throughout the binding formulas
    /// (ARCHITEKTUR §5).</summary>
    public static int Sign(this TradeDirection direction) => direction == TradeDirection.Long ? 1 : -1;
}
