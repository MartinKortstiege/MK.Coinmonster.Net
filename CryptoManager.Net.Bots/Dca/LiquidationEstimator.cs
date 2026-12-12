using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>
/// Liquidation price ESTIMATE for a linear USDT perpetual (ARCHITEKTUR §5.5). It ignores the estimated closing fee
/// that exchanges add to the maintenance margin - validation rule V04 therefore demands a buffer, and a live bot
/// always trusts the liquidation price the exchange reports.
/// <code>
/// Long:   P_liq = (A·Q − M_pos) / (Q·(1 − MMR))
/// Short:  P_liq = (A·Q + M_pos) / (Q·(1 + MMR))
/// </code>
/// M_pos is the margin backing the position: isolated = initial margin of the filled orders, cross = the account
/// equity available to the position.
/// </summary>
public static class LiquidationEstimator
{
    /// <returns>The estimated liquidation price, 0 when a Long position cannot be liquidated at any positive price
    /// (more margin than position value), or null when there is no position (quantity ≤ 0).</returns>
    public static decimal? Estimate(TradeDirection direction, decimal averagePrice, decimal quantity, decimal positionMargin, decimal maintenanceMarginRate)
    {
        if (quantity <= 0)
        {
            return null;
        }

        if (direction == TradeDirection.Long)
        {
            var price = (averagePrice * quantity - positionMargin) / (quantity * (1 - maintenanceMarginRate));
            return Math.Max(0, price);
        }

        return (averagePrice * quantity + positionMargin) / (quantity * (1 + maintenanceMarginRate));
    }

    /// <summary>Isolated position margin of an order: notional / leverage.</summary>
    public static decimal IsolatedMargin(decimal notional, decimal leverage) => notional / leverage;
}
