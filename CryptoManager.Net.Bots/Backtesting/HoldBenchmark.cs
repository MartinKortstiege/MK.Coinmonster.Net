using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Backtesting;

/// <summary>
/// Benchmark of a backtest: the bot's whole capital (its initial margin) in ONE market order at the start - buy for a
/// Long bot, sell for a Short bot - with the bot's leverage and margin mode, held to the end. Simulated by the same
/// venue as the bot (slippage, taker fee, funding, liquidation, account equity), so the figures compare 1:1.
/// </summary>
/// <param name="EntryTime">Fill time of the order; null when none could be placed (below the minimum order size).</param>
/// <param name="LiquidationPrice">Estimated at the entry (§5.5) - for display; the simulation decides.</param>
/// <param name="LiquidatedAt">When the position was liquidated; null if it survived.</param>
/// <param name="Metrics">Like the bot's: the net profit values a still open position at the last price, without an exit
/// fee; drawdown includes the unrealized result.</param>
public sealed record HoldBenchmark(
    DateTime? EntryTime,
    decimal EntryPrice,
    decimal Quantity,
    decimal? LiquidationPrice,
    DateTime? LiquidatedAt,
    BacktestMetrics Metrics,
    IReadOnlyList<EquityPoint> EquityCurve)
{
    /// <summary>Runs the benchmark over the same candles, funding, mark prices, rules and assumptions as the bot's
    /// backtest - the same liquidation rule (D3: on the mark price) included.</summary>
    public static HoldBenchmark Run(DcaBotConfig config, CandleSeries candles, IReadOnlyList<FundingPoint>? funding, SymbolTradingRules rules,
        BacktestSettings settings, CancellationToken ct = default, CandleSeries? markPrices = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        var effectiveRules = BacktestRunner.EffectiveRules(rules, settings);
        var result = BacktestRunner.Run(new HoldEngine(), new HoldState(config, effectiveRules), config.InitialMargin, candles, funding,
            effectiveRules, settings, ct: ct, markPrices: markPrices);

        var entry = result.Fills.FirstOrDefault(f => f.Kind == BacktestFillKind.Order);
        var liquidation = result.Fills.FirstOrDefault(f => f.Kind == BacktestFillKind.Liquidation);
        decimal? liquidationPrice = null;
        if (entry != null)
        {
            var backing = config.MarginMode == MarginMode.Isolated
                ? LiquidationEstimator.IsolatedMargin(entry.Quantity * entry.Price, config.Leverage)
                : (settings.AccountEquity ?? config.InitialMargin) - entry.Fee;
            liquidationPrice = LiquidationEstimator.Estimate(config.Direction, entry.Price, entry.Quantity, backing,
                effectiveRules.EffectiveMaintenanceMarginRate);
        }

        return new HoldBenchmark(entry?.Time, entry?.Price ?? 0m, entry?.Quantity ?? 0m, liquidationPrice, liquidation?.Time, result.Metrics,
            result.EquityCurve);
    }
}

/// <summary>State of <see cref="HoldEngine"/>: what to buy, and whether it did.</summary>
internal sealed record HoldState(DcaBotConfig Config, SymbolTradingRules Rules, bool Entered = false);

/// <summary>"Buy (or sell) everything at the start and hold": one market order over the whole initial margin, then
/// nothing - until a liquidation ends it.</summary>
internal sealed class HoldEngine : IBotEngine<HoldState>
{
    public string Version => "hold-1.0.0";

    public (HoldState State, IReadOnlyList<BotCommand> Commands) Handle(HoldState state, BotEvent evt) => evt switch
    {
        BotStarted started when !state.Entered => (state with { Entered = true }, Enter(state, started.ReferencePrice)),
        PositionChangedExternally { Reason: ExternalChangeReason.Liquidation } =>
            (state, [new StatusChanged(BotStatus.Stopped, BotStopReason.Liquidation, "Position liquidiert.")]),
        _ => (state, [])
    };

    private static BotCommand[] Enter(HoldState state, decimal price)
    {
        var config = state.Config;
        var quantity = DcaPriceRules.OrderQuantity(config.InitialMargin, config.Leverage, price, state.Rules.QtyStep);
        if (quantity <= 0 || quantity < state.Rules.MinQty || quantity * price < state.Rules.MinNotional)
        {
            return [new StatusChanged(BotStatus.Stopped, null, "Die Marge reicht nicht für die Mindestordergröße.")];
        }

        var side = config.Direction == TradeDirection.Long ? OrderSide.Buy : OrderSide.Sell;
        return
        [
            new EnsureMarketSetup(config.Leverage, config.MarginMode, OneWay: true),
            new PlaceOrder(new OrderRef(1, OrderRole.Base, 0, 0), side, OrderKind.Market, null, quantity, ReduceOnly: false)
        ];
    }
}
