using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>
/// The price formulas of ARCHITEKTUR §5.1/§5.3/§5.4 including their rounding direction - shared by
/// <see cref="DcaPlanner"/> (preview/validation) and <see cref="DcaEngine"/> (live/backtest), so both always produce
/// identical prices.
/// </summary>
public static class DcaPriceRules
{
    /// <summary>P_i = P₀ · (1 − dir · d_i/100), rounded away from the market (Long down, Short up).</summary>
    public static decimal AveragingOrderPrice(TradeDirection direction, decimal anchorPrice, decimal deviationPct, decimal tickSize)
        => DecimalRounding.RoundPrice(anchorPrice * (1 - direction.Sign() * deviationPct / 100), tickSize,
            direction == TradeDirection.Long ? PriceRounding.Down : PriceRounding.Up);

    /// <summary>TP = R · (1 + dir · pct/100), rounded so the profit is never below the target (Long up, Short down).
    /// Also used for the trailing take profit's activation price.</summary>
    public static decimal TakeProfitPrice(TradeDirection direction, decimal referencePrice, decimal pct, decimal tickSize)
        => DecimalRounding.RoundPrice(referencePrice * (1 + direction.Sign() * pct / 100), tickSize,
            direction == TradeDirection.Long ? PriceRounding.Up : PriceRounding.Down);

    /// <summary>SL = Ref · (1 − dir · pct/100), rounded towards the entry (Long up, Short down), never below 0.</summary>
    public static decimal StopLossPrice(TradeDirection direction, decimal referencePrice, decimal pct, decimal tickSize)
        => Math.Max(0, DecimalRounding.RoundPrice(referencePrice * (1 - direction.Sign() * pct / 100), tickSize,
            direction == TradeDirection.Long ? PriceRounding.Up : PriceRounding.Down));

    /// <summary>q = floor_step(margin · leverage / price); 0 for a non-positive price.</summary>
    public static decimal OrderQuantity(decimal margin, decimal leverage, decimal price, decimal qtyStep)
        => price > 0 ? DecimalRounding.FloorToStep(margin * leverage / price, qtyStep) : 0;

    /// <summary>The take profit's reference price R: the current average price or the base order (anchor) price.</summary>
    public static decimal TakeProfitReference(TakeProfitSettings takeProfit, decimal averagePrice, decimal anchorPrice)
        => takeProfit.Reference == Dca.TakeProfitReference.AveragePrice ? averagePrice : anchorPrice;

    /// <summary>The percentage the TP price is computed with: the TP % for regular mode, the activation % for trailing.</summary>
    public static decimal TakeProfitPct(TakeProfitSettings takeProfit)
        => takeProfit.Mode == TakeProfitMode.Regular ? takeProfit.Pct : takeProfit.TrailingActivationPct ?? takeProfit.Pct;
}
