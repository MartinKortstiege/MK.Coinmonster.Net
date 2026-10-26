using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Backtesting;

public enum VenueTriggerKind
{
    Liquidation,
    StopLoss,
    TakeProfitStop,
    LimitOrder
}

/// <summary>Something that executes when the price path reaches <paramref name="Price"/>.</summary>
public readonly record struct VenueTrigger(VenueTriggerKind Kind, decimal Price, OrderRef? Ref);

/// <summary>
/// The simulated exchange of the backtester (ARCHITEKTUR §7.2): executes <see cref="BotCommand"/>s, keeps a ONE-WAY
/// position, its margin, fees and funding, and answers with the same <see cref="BotEvent"/>s a real exchange adapter
/// would produce. It never makes a strategy decision.
/// </summary>
/// <remarks>
/// <para><b>Fill rules:</b></para>
/// <list type="bullet">
/// <item>A resting limit order fills at ITS limit price as maker once the path reaches it - also when the price
/// "gaps" past it (a resting order is matched at its own price in a real order book).</item>
/// <item>A limit order that is marketable when placed (buy above / sell below the current price) fills immediately
/// at the current price as taker. A limit exactly at the current price rests.</item>
/// <item>Market orders and closes fill at the current price with adverse slippage, as taker.</item>
/// <item>Native stops (stop loss, market take profit) trigger at their price and fill there with adverse slippage,
/// as taker - on a price GAP at the gap's end price (the first price traded after the jump).</item>
/// <item>Liquidation triggers at the estimated liquidation price (§5.5) and closes at the bankruptcy price: the
/// whole position margin (isolated) or the whole wallet (cross) is lost.</item>
/// <item>Fills are always complete (documented simplification). Reduce-only orders are clamped to the position and
/// cancelled when the position becomes flat (like Bybit).</item>
/// </list>
/// </remarks>
public sealed class SimulatedVenue
{
    private readonly List<RestingOrder> _orders = [];
    private readonly List<BacktestFill> _fills = [];
    private readonly decimal _makerFeeRate;
    private readonly decimal _takerFeeRate;
    private readonly decimal _slippage;
    private readonly decimal _maintenanceMarginRate;
    private readonly decimal _accountEquity;
    private readonly bool _recordFills;

    private decimal _leverage = 1m;
    private MarginMode _marginMode = MarginMode.Cross;
    private decimal? _stopLoss;
    private decimal? _takeProfitStop;

    private decimal _candleOpen;
    private bool _fillAboveOpen;
    private bool _fillBelowOpen;

    /// <param name="accountEquity">Equity backing a cross position (wallet before this bot's results).</param>
    /// <param name="recordFills">False: <see cref="Fills"/> stays empty (metrics-only runs; fees and PnL are kept).</param>
    public SimulatedVenue(SymbolTradingRules rules, decimal slippageBps, decimal accountEquity, bool recordFills = true)
    {
        _makerFeeRate = rules.MakerFeeRate;
        _takerFeeRate = rules.TakerFeeRate;
        _slippage = slippageBps / 10_000m;
        _maintenanceMarginRate = rules.EffectiveMaintenanceMarginRate;
        _accountEquity = accountEquity;
        _recordFills = recordFills;
    }

    /// <summary>Signed position quantity: positive long, negative short, 0 flat.</summary>
    public decimal Position { get; private set; }

    public decimal EntryPrice { get; private set; }

    /// <summary>Initial margin bound by the open position (notional / leverage at entry).</summary>
    public decimal PositionMargin { get; private set; }

    public decimal RealizedGross { get; private set; }

    public decimal Fees { get; private set; }

    /// <summary>Signed: negative = paid.</summary>
    public decimal Funding { get; private set; }

    public bool Liquidated { get; private set; }

    public IReadOnlyList<BacktestFill> Fills => _fills;

    public int PositionSign => Math.Sign(Position);

    /// <summary>Wallet balance excluding unrealized PnL - what backs a cross position.</summary>
    public decimal WalletBalance => _accountEquity + RealizedGross - Fees + Funding;

    public decimal Unrealized(decimal price) => Position * (price - EntryPrice);

    /// <summary>Estimated liquidation price of the open position (§5.5), null when flat.</summary>
    public decimal? LiquidationPrice
        => Position == 0
            ? null
            : LiquidationEstimator.Estimate(Position > 0 ? TradeDirection.Long : TradeDirection.Short, EntryPrice, Math.Abs(Position),
                BackingMargin, _maintenanceMarginRate);

    private decimal BackingMargin => _marginMode == MarginMode.Isolated ? PositionMargin : WalletBalance;

    // ================================================================================== commands

    /// <summary>Executes one engine command at the current path price; resulting events go to <paramref name="events"/>.</summary>
    public void Apply(BotCommand command, DateTime time, decimal price, List<BotEvent> events)
    {
        switch (command)
        {
            case EnsureMarketSetup setup:
                _leverage = setup.Leverage;
                _marginMode = setup.MarginMode;
                break;
            case PlaceOrder order:
                PlaceOrder(order, time, price, events);
                break;
            case CancelOrder cancel:
                var index = _orders.FindIndex(o => o.Ref == cancel.Ref);
                if (index >= 0)
                {
                    _orders.RemoveAt(index);
                    events.Add(new OrderCanceled(time, cancel.Ref));
                }

                break;
            case SetPositionStop stop:
                if (stop.Kind == PositionStopKind.StopLoss)
                {
                    _stopLoss = stop.TriggerPrice;
                }
                else
                {
                    _takeProfitStop = stop.TriggerPrice;
                }

                break;
            case ClearPositionStop clear:
                if (clear.Kind == PositionStopKind.StopLoss)
                {
                    _stopLoss = null;
                }
                else
                {
                    _takeProfitStop = null;
                }

                break;
            case ClosePosition close:
                var closeQuantity = Math.Min(close.Quantity, Math.Abs(Position));
                if (closeQuantity <= 0 || SideSign(close.Side) == PositionSign)
                {
                    events.Add(new OrderRejected(time, close.Ref, "Keine passende Position zum Schließen."));
                    break;
                }

                var closePrice = WithSlippage(price, close.Side);
                var closeFee = Fill(time, close.Ref, BacktestFillKind.Order, close.Side, closeQuantity, closePrice, isMaker: false, out var afterClose);
                events.Add(new OrderFilled(time, close.Ref, closeQuantity, closePrice, closeFee, false));
                events.AddRange(afterClose);
                break;
            // Journal, StatusChanged, ScheduleTimer, CycleClosed: nothing for the exchange to do.
        }
    }

    private void PlaceOrder(PlaceOrder order, DateTime time, decimal price, List<BotEvent> events)
    {
        var quantity = order.Quantity;
        if (order.ReduceOnly)
        {
            if (Position == 0 || SideSign(order.Side) == PositionSign)
            {
                events.Add(new OrderRejected(time, order.Ref, "Reduce-only-Order ohne passende Position."));
                return;
            }

            quantity = Math.Min(quantity, Math.Abs(Position));
        }

        if (quantity <= 0)
        {
            events.Add(new OrderRejected(time, order.Ref, "Menge 0."));
            return;
        }

        var marketable = order.Kind == OrderKind.Market
                         || (order.Side == OrderSide.Buy ? order.Price > price : order.Price < price);
        if (!marketable)
        {
            _orders.Add(new RestingOrder(order.Ref, order.Side, order.Price!.Value, quantity, order.ReduceOnly));
            return;
        }

        // Market: current price with slippage. Marketable limit: crosses the book at the current price.
        var fillPrice = order.Kind == OrderKind.Market ? WithSlippage(price, order.Side) : price;
        var fee = Fill(time, order.Ref, BacktestFillKind.Order, order.Side, quantity, fillPrice, isMaker: false, out var after);
        events.Add(new OrderFilled(time, order.Ref, quantity, fillPrice, fee, false));
        events.AddRange(after);
    }

    // ================================================================================== price path

    /// <summary>
    /// The nearest trigger strictly on the way from <paramref name="from"/> to <paramref name="to"/> (both
    /// inclusive): moving down - buy limits, a long's stop loss and liquidation, a short's market TP; moving up - the
    /// mirror image. Ties: liquidation before stop loss before take profit before limit orders.
    /// </summary>
    /// <param name="includeLiquidation">False when the liquidation is checked against the mark price instead
    /// (<see cref="MarkLiquidationFraction"/>, D3).</param>
    public bool TryFindTrigger(decimal from, decimal to, out VenueTrigger trigger, bool includeLiquidation = true)
    {
        trigger = default;
        if (from == to)
        {
            return false;
        }

        var down = to < from;
        var found = false;

        void Consider(VenueTriggerKind kind, decimal price, OrderRef? orderRef, ref VenueTrigger best)
        {
            var inRange = down ? price <= from && price >= to : price >= from && price <= to;
            if (!inRange)
            {
                return;
            }

            var better = !found
                         || (down ? price > best.Price : price < best.Price)
                         || (price == best.Price && kind < best.Kind);
            if (better)
            {
                best = new VenueTrigger(kind, price, orderRef);
                found = true;
            }
        }

        if (Position != 0)
        {
            var isLong = Position > 0;
            if (includeLiquidation && LiquidationPrice is { } liquidation && isLong == down)
            {
                Consider(VenueTriggerKind.Liquidation, liquidation, null, ref trigger);
            }

            if (_stopLoss is { } stopLoss && isLong == down)
            {
                Consider(VenueTriggerKind.StopLoss, stopLoss, null, ref trigger);
            }

            if (_takeProfitStop is { } takeProfit && isLong != down)
            {
                Consider(VenueTriggerKind.TakeProfitStop, takeProfit, null, ref trigger);
            }
        }

        foreach (var order in _orders)
        {
            if ((order.Side == OrderSide.Buy) == down)
            {
                Consider(VenueTriggerKind.LimitOrder, order.Price, order.Ref, ref trigger);
            }
        }

        return found;
    }

    /// <summary>
    /// Where on a straight move of the MARK price from <paramref name="markFrom"/> to <paramref name="markTo"/> - as
    /// a fraction 0..1 of the segment, not before <paramref name="fromFraction"/> - the open position's liquidation
    /// price is reached; null when it isn't (or flat). D3: exchanges liquidate on the mark price.
    /// </summary>
    public decimal? MarkLiquidationFraction(decimal markFrom, decimal markTo, decimal fromFraction)
    {
        if (LiquidationPrice is not { } liquidation)
        {
            return null;
        }

        var isLong = Position > 0;
        var markNow = markFrom + (markTo - markFrom) * fromFraction;
        if (isLong ? markNow <= liquidation : markNow >= liquidation)
        {
            return fromFraction;
        }

        // Not reached yet at fromFraction, so a reaching segment moves towards it and markTo != markFrom.
        return (isLong ? markTo <= liquidation : markTo >= liquidation)
            ? (liquidation - markFrom) / (markTo - markFrom)
            : null;
    }

    /// <param name="gap">The segment is a price jump (previous close → open): stops fill at <paramref name="segmentEnd"/>.</param>
    public void Execute(VenueTrigger trigger, DateTime time, bool gap, decimal segmentEnd, List<BotEvent> events)
    {
        switch (trigger.Kind)
        {
            case VenueTriggerKind.LimitOrder:
            {
                var index = _orders.FindIndex(o => o.Ref == trigger.Ref);
                var order = _orders[index];
                _orders.RemoveAt(index);
                var quantity = order.ReduceOnly ? Math.Min(order.Quantity, Math.Abs(Position)) : order.Quantity;
                if (quantity <= 0)
                {
                    events.Add(new OrderCanceled(time, order.Ref));
                    return;
                }

                var fee = Fill(time, order.Ref, BacktestFillKind.Order, order.Side, quantity, order.Price, isMaker: true, out var after);
                events.Add(new OrderFilled(time, order.Ref, quantity, order.Price, fee, true));
                events.AddRange(after);
                return;
            }
            case VenueTriggerKind.StopLoss or VenueTriggerKind.TakeProfitStop:
            {
                var side = Position > 0 ? OrderSide.Sell : OrderSide.Buy;
                var price = WithSlippage(gap ? segmentEnd : trigger.Price, side);
                var kind = trigger.Kind == VenueTriggerKind.StopLoss ? BacktestFillKind.StopLoss : BacktestFillKind.TakeProfitStop;
                var fee = Fill(time, null, kind, side, Math.Abs(Position), price, isMaker: false, out var after);
                events.Add(new PositionChangedExternally(time, 0m, null,
                    trigger.Kind == VenueTriggerKind.StopLoss ? ExternalChangeReason.StopLoss : ExternalChangeReason.TakeProfit, price, fee));
                events.AddRange(after);
                return;
            }
            case VenueTriggerKind.Liquidation:
            {
                var quantity = Math.Abs(Position);
                var bankruptcy = Math.Max(0, EntryPrice - Math.Sign(Position) * BackingMargin / quantity);
                var side = Position > 0 ? OrderSide.Sell : OrderSide.Buy;
                Liquidated = true;
                Fill(time, null, BacktestFillKind.Liquidation, side, quantity, bankruptcy, isMaker: false, out var after, feeRate: 0m);
                events.Add(new PositionChangedExternally(time, 0m, null, ExternalChangeReason.Liquidation, bankruptcy, 0m));
                events.AddRange(after);
                return;
            }
        }
    }

    /// <summary>A funding settlement at <paramref name="markPrice"/>: amount = −position · mark · rate (positive rate:
    /// longs pay, shorts receive).</summary>
    public void ApplyFunding(DateTime time, decimal rate, decimal markPrice, List<BotEvent> events)
    {
        if (Position == 0)
        {
            return;
        }

        var amount = -Position * markPrice * rate;
        Funding += amount;
        events.Add(new FundingApplied(time, amount));
    }

    /// <summary>Starts ambiguity tracking for a candle (fills above and below its open).</summary>
    public void BeginCandle(decimal open)
    {
        _candleOpen = open;
        _fillAboveOpen = false;
        _fillBelowOpen = false;
    }

    public bool CandleWasAmbiguous => _fillAboveOpen && _fillBelowOpen;

    // ================================================================================== accounting

    private decimal Fill(DateTime time, OrderRef? orderRef, BacktestFillKind kind, OrderSide side, decimal quantity, decimal price, bool isMaker,
        out List<BotEvent> afterEvents, decimal? feeRate = null)
    {
        afterEvents = [];
        var fee = quantity * price * (feeRate ?? (isMaker ? _makerFeeRate : _takerFeeRate));
        Fees += fee;
        if (_recordFills)
        {
            _fills.Add(new BacktestFill(time, orderRef, kind, side, quantity, price, fee, isMaker));
        }
        _fillAboveOpen |= price > _candleOpen;
        _fillBelowOpen |= price < _candleOpen;

        var signed = SideSign(side) * quantity;
        if (Position == 0 || Math.Sign(Position) == Math.Sign(signed))
        {
            var absolute = Math.Abs(Position) + quantity;
            EntryPrice = (Math.Abs(Position) * EntryPrice + quantity * price) / absolute;
            Position += signed;
            PositionMargin += quantity * price / _leverage;
            return fee;
        }

        var closing = Math.Min(quantity, Math.Abs(Position));
        RealizedGross += Math.Sign(Position) * closing * (price - EntryPrice);
        PositionMargin -= PositionMargin * closing / Math.Abs(Position);
        Position += Math.Sign(signed) * closing;

        var remaining = quantity - closing;
        if (remaining > 0)
        {
            // Flip to the other side (never done by the DCA engine, kept correct anyway).
            Position = Math.Sign(signed) * remaining;
            EntryPrice = price;
            PositionMargin = remaining * price / _leverage;
        }

        if (Position == 0)
        {
            EntryPrice = 0;
            PositionMargin = 0;
            _stopLoss = null;
            _takeProfitStop = null;
            for (var i = _orders.Count - 1; i >= 0; i--)
            {
                if (_orders[i].ReduceOnly)
                {
                    afterEvents.Add(new OrderCanceled(time, _orders[i].Ref));
                    _orders.RemoveAt(i);
                }
            }

            afterEvents.Reverse();
        }

        return fee;
    }

    private decimal WithSlippage(decimal price, OrderSide side) => side == OrderSide.Buy ? price * (1 + _slippage) : price * (1 - _slippage);

    private static int SideSign(OrderSide side) => side == OrderSide.Buy ? 1 : -1;

    private sealed record RestingOrder(OrderRef Ref, OrderSide Side, decimal Price, decimal Quantity, bool ReduceOnly);
}
