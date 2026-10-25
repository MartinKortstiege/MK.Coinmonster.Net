using System.Globalization;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Charts.Abstractions;
using TradingColors = CryptoManager.Net.Charts.Theme.AppTheme.TradingColors;

namespace CoinMonsterMaui.Net.Services.Bots
{
    /// <summary>What the DCA overlay currently shows. Only the preview exists in P6; backtest results follow with
    /// P7 and the running bot with stage 2 (ARCHITEKTUR §7.4).</summary>
    public enum DcaOverlayMode
    {
        Preview,
        Result,
        Live
    }

    /// <summary>
    /// Translates a DCA plan into chart overlay records (story DCA-6, AK 1): base order, every averaging order
    /// ("MO n · Menge"), take profit, stop loss and the estimated liquidation with all orders filled. The chart only
    /// knows <see cref="ChartOverlay"/> - Charts has no reference to the bot library (decision E2), so the
    /// translation lives here in the host.
    /// </summary>
    public sealed class DcaOverlaySource : IChartOverlaySource
    {
        private static readonly CultureInfo Display = CultureInfo.GetCultureInfo("de-CH");

        public ChartOverlay Current { get; private set; } = ChartOverlay.Empty;

        public DcaOverlayMode Mode { get; private set; } = DcaOverlayMode.Preview;

        public event Action? Changed;

        /// <param name="chartSymbol">The chart's symbol id the plan was computed for - the chart draws nothing while
        /// it shows another one.</param>
        /// <param name="plan">Null (no price/rules yet, or not plannable) clears the preview.</param>
        public void ShowPreview(string chartSymbol, DcaPlan? plan)
        {
            Mode = DcaOverlayMode.Preview;
            Publish(plan == null ? ChartOverlay.Empty : BuildPreview(chartSymbol, plan));
        }

        public void Clear() => Publish(ChartOverlay.Empty);

        public static ChartOverlay BuildPreview(string chartSymbol, DcaPlan plan)
        {
            var lines = new List<OverlayPriceLine>();
            var baseOrder = plan.BaseOrder;

            lines.Add(new OverlayPriceLine("dca-base", baseOrder.Price, TradingColors.Entry, OverlayLineStyle.Solid,
                $"Basis · {Quantity(baseOrder.Quantity)}", AxisLabel: true));

            foreach (var order in plan.Orders.Skip(1))
            {
                // No axis label per averaging order - with 10+ orders the price scale would be buried under badges.
                lines.Add(new OverlayPriceLine($"dca-mo{order.Index}", order.Price, TradingColors.Averaging, OverlayLineStyle.Dashed,
                    $"MO {order.Index} · {Quantity(order.Quantity)}", AxisLabel: false));
            }

            // The TP after the base order is the one that applies when the cycle starts; it moves with every fill.
            lines.Add(new OverlayPriceLine("dca-tp", baseOrder.TakeProfitPriceAfter, TradingColors.Up, OverlayLineStyle.Dashed,
                $"Take Profit · ≈ {Money(baseOrder.ProfitAtTakeProfit.Gross)}", AxisLabel: true));

            if (plan.StopLossPrice is { } stopLoss)
            {
                lines.Add(new OverlayPriceLine("dca-sl", stopLoss, TradingColors.Down, OverlayLineStyle.Dashed,
                    "Stop Loss", AxisLabel: true));
            }

            if (plan.LastOrder.LiquidationPrice is { } liquidation)
            {
                lines.Add(new OverlayPriceLine("dca-liq", liquidation, TradingColors.Liquidation, OverlayLineStyle.Dotted,
                    "Liquidation (alle MOs gefüllt)", AxisLabel: true));
            }

            return new ChartOverlay(lines, [], []) { Symbol = chartSymbol };
        }

        private void Publish(ChartOverlay overlay)
        {
            Current = overlay;
            Changed?.Invoke();
        }

        private static string Quantity(decimal quantity) => quantity.ToString("0.########", Display);

        private static string Money(decimal value) => value.ToString("N2", Display);
    }
}
