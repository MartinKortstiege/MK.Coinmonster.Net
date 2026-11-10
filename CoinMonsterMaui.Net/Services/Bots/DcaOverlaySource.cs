using System.Globalization;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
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
        /// <param name="condition">The averaging condition (I3) - its MOs are drawn dotted, as they rest or are bought only
        /// while it holds.</param>
        /// <param name="impulseTrailing">DCA-17 acts: the TP's label says it may become a ride.</param>
        /// <param name="reentryPullbackPct">DCA-18 acts: after the TP the bot waits for this pullback - drawn as a line.</param>
        public void ShowPreview(string chartSymbol, DcaPlan? plan, AveragingCondition? condition = null, bool impulseTrailing = false,
            decimal? reentryPullbackPct = null)
        {
            Mode = DcaOverlayMode.Preview;
            Publish(plan == null ? ChartOverlay.Empty : BuildPreview(chartSymbol, plan, condition, impulseTrailing, reentryPullbackPct));
        }

        /// <summary>Backtest result (story DCA-6 AK 2): a marker per fill and, per cycle, time-bounded segments for the
        /// average price and the take profit as they moved with every averaging fill. Stays until <see cref="ShowPreview"/>
        /// - the page switches back as soon as the configuration changes.</summary>
        public void ShowResult(string chartSymbol, BacktestResult result, DcaBotConfig config)
        {
            Mode = DcaOverlayMode.Result;
            Publish(BuildResult(chartSymbol, result, config));
        }

        public void Clear() => Publish(ChartOverlay.Empty);

        public static ChartOverlay BuildResult(string chartSymbol, BacktestResult result, DcaBotConfig config)
        {
            var segments = new List<OverlaySegment>();
            foreach (var (level, index) in BacktestCycleLevels.Compute(result, config).Select((l, i) => (l, i)))
            {
                segments.Add(new OverlaySegment($"avg-{index}", level.From, level.To, level.AveragePrice, TradingColors.Entry, OverlayLineStyle.Solid, null));
                segments.Add(new OverlaySegment($"tp-{index}", level.From, level.To, level.TakeProfitPrice, TradingColors.Up, OverlayLineStyle.Dashed, null));
            }

            segments.AddRange(ReentryWaits(result, config));

            // Entries point in the trade's direction (Long buys: up), exits the other way.
            var entryShape = config.Direction == TradeDirection.Long ? OverlayMarkerShape.ArrowUp : OverlayMarkerShape.ArrowDown;
            var exitShape = config.Direction == TradeDirection.Long ? OverlayMarkerShape.ArrowDown : OverlayMarkerShape.ArrowUp;
            // DCA-17: the exits of impulse rides - the floor is the stop at the exchange, the others a market close.
            var rideExits = result.Cycles.Where(c => c.Reason == CloseReason.ImpulseTrailing).Select(c => c.ClosedAt).ToHashSet();
            var markers = result.Fills.Select(fill => fill.Kind switch
            {
                BacktestFillKind.StopLoss when rideExits.Contains(fill.Time) => new OverlayMarker(fill.Time, fill.Price, exitShape, TradingColors.Up, "Boden"),
                _ when fill.OrderRef?.Role == OrderRole.Close && rideExits.Contains(fill.Time) =>
                    new OverlayMarker(fill.Time, fill.Price, exitShape, TradingColors.Up, "Ritt"),
                BacktestFillKind.StopLoss => new OverlayMarker(fill.Time, fill.Price, exitShape, TradingColors.Down, "SL"),
                BacktestFillKind.TakeProfitStop => new OverlayMarker(fill.Time, fill.Price, exitShape, TradingColors.Up, "TP"),
                BacktestFillKind.Liquidation => new OverlayMarker(fill.Time, fill.Price, exitShape, TradingColors.Liquidation, "Liq"),
                _ => fill.OrderRef?.Role switch
                {
                    OrderRole.Base => new OverlayMarker(fill.Time, fill.Price, entryShape, TradingColors.Entry, "B"),
                    OrderRole.Averaging => new OverlayMarker(fill.Time, fill.Price, entryShape, TradingColors.Averaging, $"MO{fill.OrderRef.Value.Index}"),
                    OrderRole.TakeProfit => new OverlayMarker(fill.Time, fill.Price, exitShape, TradingColors.Up, "TP"),
                    _ => new OverlayMarker(fill.Time, fill.Price, exitShape, TradingColors.Neutral, "Close")
                }
            }).ToList();

            return new ChartOverlay([], segments, markers) { Symbol = chartSymbol };
        }

        /// <summary>DCA-18: after every profit close the pullback level the bot waited for, until the next cycle started
        /// (or the data ended).</summary>
        private static IEnumerable<OverlaySegment> ReentryWaits(BacktestResult result, DcaBotConfig config)
        {
            if (DcaDynamics.Reentry(config) is not { } reentry)
            {
                yield break;
            }

            var sign = config.Direction == TradeDirection.Long ? 1 : -1;
            for (var i = 0; i < result.Cycles.Count; i++)
            {
                var cycle = result.Cycles[i];
                if (cycle.Reason is not (CloseReason.TakeProfit or CloseReason.TrailingTakeProfit or CloseReason.ImpulseTrailing)
                    || result.Fills.LastOrDefault(f => f.Time == cycle.ClosedAt && f.OrderRef is not { IsEntry: true }) is not { } exit)
                {
                    continue;
                }

                var until = i + 1 < result.Cycles.Count ? result.Cycles[i + 1].StartedAt : result.Metrics.To;
                yield return new OverlaySegment($"reentry-{i}", cycle.ClosedAt, until, exit.Price * (1 - sign * reentry.PullbackPct / 100),
                    TradingColors.Neutral, OverlayLineStyle.Dotted, "Rücksetzer");
            }
        }

        public static ChartOverlay BuildPreview(string chartSymbol, DcaPlan plan, AveragingCondition? condition = null, bool impulseTrailing = false,
            decimal? reentryPullbackPct = null)
        {
            var lines = new List<OverlayPriceLine>();
            var baseOrder = plan.BaseOrder;

            lines.Add(new OverlayPriceLine("dca-base", baseOrder.Price, TradingColors.Entry, OverlayLineStyle.Solid,
                $"Basis · {Quantity(baseOrder.Quantity)}", AxisLabel: true));

            var (moStyle, moSuffix) = condition?.Mode switch
            {
                AveragingConditionMode.PlaceWhileTrue => (OverlayLineStyle.Dotted, " · bedingt"),
                AveragingConditionMode.MarketAfterLevel => (OverlayLineStyle.Dotted, " · bedingt, Markt"),
                _ => (OverlayLineStyle.Dashed, "")
            };
            foreach (var order in plan.Orders.Skip(1))
            {
                // No axis label per averaging order - with 10+ orders the price scale would be buried under badges.
                lines.Add(new OverlayPriceLine($"dca-mo{order.Index}", order.Price, TradingColors.Averaging, moStyle,
                    $"MO {order.Index} · {Quantity(order.Quantity)}{moSuffix}", AxisLabel: false));
            }

            // The TP after the base order is the one that applies when the cycle starts; it moves with every fill.
            lines.Add(new OverlayPriceLine("dca-tp", baseOrder.TakeProfitPriceAfter, TradingColors.Up, OverlayLineStyle.Dashed,
                $"Take Profit · ≈ {Money(baseOrder.ProfitAtTakeProfit.Gross)}{(impulseTrailing ? " · Impuls-Trailing möglich" : "")}", AxisLabel: true));

            if (reentryPullbackPct is { } pullback)
            {
                // DCA-18: after the TP the next cycle waits for this pullback (then for the reversal).
                var sign = plan.Direction == TradeDirection.Long ? 1 : -1;
                lines.Add(new OverlayPriceLine("dca-reentry", baseOrder.TakeProfitPriceAfter * (1 - sign * pullback / 100), TradingColors.Neutral,
                    OverlayLineStyle.Dotted, $"Nach dem TP: Wiedereinstieg erst nach Rücksetzer {pullback.ToString("0.##", Display)} %", AxisLabel: false));
            }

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
