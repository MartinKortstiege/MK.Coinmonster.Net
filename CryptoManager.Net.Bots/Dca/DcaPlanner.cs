using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>
/// Computes the complete order ladder of a DCA configuration - exactly the binding formulas of ARCHITEKTUR §5.1-§5.6.
/// Pure and deterministic: same inputs, same plan. Validation of the result is <see cref="DcaConfigValidator"/>'s
/// job; the planner only refuses inputs it cannot compute at all (see the exceptions).
/// </summary>
public static class DcaPlanner
{
    /// <param name="referencePrice">P₀ - the current price for a preview, the real base-order fill price for a
    /// running cycle.</param>
    /// <param name="crossAccountEquity">Equity backing a cross-margin position; null = the config's initial margin
    /// (the conservative backtest default, ARCHITEKTUR §5.5).</param>
    /// <exception cref="ArgumentOutOfRangeException">Reference price or leverage ≤ 0, negative averaging count, or a
    /// ladder reaching <see cref="DcaLadder.MaxCoveragePct"/>.</exception>
    public static DcaPlan Plan(DcaBotConfig config, decimal referencePrice, SymbolTradingRules rules, decimal? crossAccountEquity = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(referencePrice);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.Leverage, nameof(config.Leverage));
        ArgumentOutOfRangeException.ThrowIfNegative(config.Averaging.Count, nameof(config.Averaging.Count));

        var direction = config.Direction;
        var dir = direction.Sign();
        var leverage = config.Leverage;
        var count = config.Averaging.Count;
        var mmr = rules.EffectiveMaintenanceMarginRate;
        var crossEquity = crossAccountEquity ?? config.InitialMargin;

        var deviations = DcaLadder.DeviationsPct(config.Averaging.StepPct, config.Averaging.StepMultiplier, count);
        var averagingMargins = DcaLadder.AveragingMargins(config.Averaging.Margin, count, config.Averaging.AmountMultiplier);

        // 1. Raw ladder: price, margin, rounded quantity, notional per order (§5.1).
        var orderCount = count + 1;
        var deviation = new decimal[orderCount];
        var price = new decimal[orderCount];
        var margin = new decimal[orderCount];
        var quantity = new decimal[orderCount];
        var notional = new decimal[orderCount];
        var entryFeeRate = new decimal[orderCount];

        price[0] = referencePrice;
        margin[0] = config.BaseOrder.Margin;
        entryFeeRate[0] = config.BaseOrder.OrderType == DcaOrderType.Limit ? rules.MakerFeeRate : rules.TakerFeeRate;

        // Averaging orders are resting limit orders "away from the market": Long rounds down, Short rounds up.
        var averagingRounding = direction == TradeDirection.Long ? PriceRounding.Down : PriceRounding.Up;
        for (var i = 1; i < orderCount; i++)
        {
            deviation[i] = deviations[i - 1];
            price[i] = DecimalRounding.RoundPrice(referencePrice * (1 - dir * deviation[i] / 100), rules.TickSize, averagingRounding);
            margin[i] = averagingMargins[i - 1];
            entryFeeRate[i] = rules.MakerFeeRate;
        }

        for (var i = 0; i < orderCount; i++)
        {
            quantity[i] = price[i] > 0 ? DecimalRounding.FloorToStep(margin[i] * leverage / price[i], rules.QtyStep) : 0;
            notional[i] = quantity[i] * price[i];
        }

        // 2. Position after each stage (§5.3). Without any quantity yet (a V02 case) the order's own price stands in
        // for the average so every later value stays computable.
        var cumulativeQuantity = new decimal[orderCount];
        var cumulativeNotional = new decimal[orderCount];
        var average = new decimal[orderCount];
        decimal runningQuantity = 0;
        decimal runningNotional = 0;
        for (var i = 0; i < orderCount; i++)
        {
            runningQuantity += quantity[i];
            runningNotional += notional[i];
            cumulativeQuantity[i] = runningQuantity;
            cumulativeNotional[i] = runningNotional;
            average[i] = runningQuantity > 0 ? runningNotional / runningQuantity : price[i];
        }

        var maxWeightedAverage = average[orderCount - 1];

        // 3. TP / SL / liquidation / profit per stage (§5.3-§5.6).
        var tp = config.TakeProfit;
        var takeProfitRounding = direction == TradeDirection.Long ? PriceRounding.Up : PriceRounding.Down;
        var stopLossRounding = direction == TradeDirection.Long ? PriceRounding.Up : PriceRounding.Down;
        var tpPct = tp.Mode == TakeProfitMode.Regular ? tp.Pct : tp.TrailingActivationPct ?? tp.Pct;
        var trailingDeviationPct = tp.TrailingDeviationPct ?? 0;
        var exitFeeRate = tp.Mode == TakeProfitMode.Regular && tp.OrderType == DcaOrderType.Limit ? rules.MakerFeeRate : rules.TakerFeeRate;

        var orders = new PlannedOrder[orderCount];
        decimal entryFees = 0;
        for (var i = 0; i < orderCount; i++)
        {
            entryFees += notional[i] * entryFeeRate[i];

            var tpReference = tp.Reference == TakeProfitReference.AveragePrice ? average[i] : referencePrice;
            var takeProfitPrice = DecimalRounding.RoundPrice(tpReference * (1 + dir * tpPct / 100), rules.TickSize, takeProfitRounding);

            // Trailing TP: worst exit right after activation is one deviation behind the activation price.
            var exitPrice = tp.Mode == TakeProfitMode.Regular ? takeProfitPrice : takeProfitPrice * (1 - dir * trailingDeviationPct / 100);
            var gross = dir * cumulativeQuantity[i] * (exitPrice - average[i]);
            var fees = entryFees + cumulativeQuantity[i] * exitPrice * exitFeeRate;

            decimal? stopLossPrice = null;
            if (config.StopLoss.Enabled)
            {
                var slReference = config.StopLoss.Reference == StopLossReference.MaxWeightedAverage ? maxWeightedAverage : average[i];
                stopLossPrice = Math.Max(0, DecimalRounding.RoundPrice(slReference * (1 - dir * config.StopLoss.Pct / 100), rules.TickSize, stopLossRounding));
            }

            var isolatedLiquidation = LiquidationEstimator.Estimate(direction, average[i], cumulativeQuantity[i],
                LiquidationEstimator.IsolatedMargin(cumulativeNotional[i], leverage), mmr);
            var crossLiquidation = LiquidationEstimator.Estimate(direction, average[i], cumulativeQuantity[i], crossEquity, mmr);

            orders[i] = new PlannedOrder(
                Role: i == 0 ? PlannedOrderRole.Base : PlannedOrderRole.Averaging,
                Index: i,
                DeviationPct: deviation[i],
                Price: price[i],
                Margin: margin[i],
                Quantity: quantity[i],
                Notional: notional[i],
                CumulativeQuantity: cumulativeQuantity[i],
                CumulativeNotional: cumulativeNotional[i],
                AveragePriceAfter: average[i],
                TakeProfitPriceAfter: takeProfitPrice,
                StopLossPriceAfter: stopLossPrice,
                LiquidationPrice: config.MarginMode == MarginMode.Isolated ? isolatedLiquidation : crossLiquidation,
                LiquidationPriceIsolated: isolatedLiquidation,
                LiquidationPriceCross: crossLiquidation,
                ProfitAtTakeProfit: new ProfitEstimate(gross, fees, gross - fees));
        }

        return new DcaPlan(
            Direction: direction,
            MarginMode: config.MarginMode,
            Leverage: leverage,
            AnchorPrice: referencePrice,
            Orders: orders,
            MaxWeightedAveragePrice: maxWeightedAverage,
            CoveragePct: count > 0 ? deviation[count] : 0,
            PlannedMargin: config.InitialMargin,
            BoundMargin: cumulativeNotional[orderCount - 1] / leverage,
            MaintenanceMarginRate: mmr,
            CrossAccountEquity: crossEquity);
    }
}
