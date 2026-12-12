using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Dca;

public enum PlannedOrderRole
{
    Base,
    Averaging
}

/// <summary>Estimated profit when the take profit is hit at a given ladder stage.</summary>
/// <param name="Gross">dir · Q · (exit − A) - Bitsgap's "GuV" display (before fees).</param>
/// <param name="Fees">Entry fees of all filled orders up to this stage plus the exit fee.</param>
/// <param name="Net">Gross − Fees.</param>
public sealed record ProfitEstimate(decimal Gross, decimal Fees, decimal Net);

/// <summary>
/// One order of the ladder plus the position state after it (and all orders before it) filled. Index 0 is always
/// the base order, 1..N the averaging orders ("MO 1".."MO N").
/// </summary>
/// <param name="DeviationPct">d_i: distance from the anchor in percent (0 for the base order).</param>
/// <param name="Price">Order price, rounded to the tick (base order: the reference/anchor price as given).</param>
/// <param name="Margin">Configured margin of this order (before quantity rounding).</param>
/// <param name="Quantity">Rounded DOWN to the quantity step (decided 2026-10-23).</param>
/// <param name="Notional">Quantity · Price.</param>
/// <param name="TakeProfitPriceAfter">Regular TP: the TP price; Trailing TP: the activation price.</param>
/// <param name="StopLossPriceAfter">Null when the stop loss is disabled.</param>
/// <param name="LiquidationPrice">Estimate for the config's margin mode (isolated or cross); null without position.</param>
/// <param name="LiquidationPriceIsolated">Estimate with isolated margin (filled orders' initial margin).</param>
/// <param name="LiquidationPriceCross">Estimate with the cross account equity used for the plan.</param>
/// <param name="ProfitAtTakeProfit">Estimated result if the take profit is hit right after this stage.</param>
public sealed record PlannedOrder(
    PlannedOrderRole Role,
    int Index,
    decimal DeviationPct,
    decimal Price,
    decimal Margin,
    decimal Quantity,
    decimal Notional,
    decimal CumulativeQuantity,
    decimal CumulativeNotional,
    decimal AveragePriceAfter,
    decimal TakeProfitPriceAfter,
    decimal? StopLossPriceAfter,
    decimal? LiquidationPrice,
    decimal? LiquidationPriceIsolated,
    decimal? LiquidationPriceCross,
    ProfitEstimate ProfitAtTakeProfit);

/// <summary>
/// The complete order ladder of one cycle as computed by <see cref="DcaPlanner"/> (ARCHITEKTUR §5) - used for the
/// live preview, validation, and (with the real anchor) by the engine.
/// </summary>
/// <param name="AnchorPrice">P₀ - the reference price used for planning.</param>
/// <param name="MaxWeightedAveragePrice">A_max - the average price if all averaging orders filled.</param>
/// <param name="CoveragePct">d_N - distance of the last averaging order from the anchor (0 without averaging orders).</param>
/// <param name="PlannedMargin">The configured initial margin (base + averaging).</param>
/// <param name="BoundMargin">Σ Notional / Leverage - the margin actually used after quantity rounding.</param>
/// <param name="CrossAccountEquity">The account equity the cross liquidation estimates are based on.</param>
public sealed record DcaPlan(
    TradeDirection Direction,
    MarginMode MarginMode,
    decimal Leverage,
    decimal AnchorPrice,
    IReadOnlyList<PlannedOrder> Orders,
    decimal MaxWeightedAveragePrice,
    decimal CoveragePct,
    decimal PlannedMargin,
    decimal BoundMargin,
    decimal MaintenanceMarginRate,
    decimal CrossAccountEquity)
{
    /// <summary>Planned minus bound margin - margin not used because quantities are rounded down. Shown in the UI.</summary>
    public decimal RoundingRemainder => PlannedMargin - BoundMargin;

    public PlannedOrder BaseOrder => Orders[0];

    public PlannedOrder LastOrder => Orders[^1];

    /// <summary>Stop loss after ALL orders filled (the worst case); null when disabled.</summary>
    public decimal? StopLossPrice => LastOrder.StopLossPriceAfter;
}
