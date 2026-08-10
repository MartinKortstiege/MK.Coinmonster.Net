using CryptoExchange.Net.SharedApis;
using System.Text.Json;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Turns raw exchange order/position updates for a Master account into MasterEvents. Pure and stateless
    /// (state is threaded explicitly in/out) so it's unit-testable without any socket/REST dependency.
    /// </summary>
    public static class MasterOrderClassifier
    {
        private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNamingPolicy = null };

        /// <summary>
        /// Classifies a Spot order update.
        /// TP/SL heuristic: v1 spot copytrading is long-only, so a TP/SL is always a Sell-side trigger order
        /// (SharedSpotOrder.IsTriggerOrder + TriggerPrice — there is no "Stop"/"StopLimit" SharedOrderType).
        /// Direction relative to the tracked entry price decides which: priced above entry = take-profit,
        /// below entry = stop-loss. This can't classify a trigger order for a symbol whose entry was never
        /// observed (e.g. a pre-existing position bought before tracking started, or across a service
        /// restart) — a known, accepted v1 gap, documented in MasterTrackerService.
        /// </summary>
        public static (MasterEvent? Event, MasterTrackingState State) ClassifySpotOrder(int groupId, int masterAccountId, SharedSpotOrder order, MasterTrackingState state, DateTime timestamp)
        {
            if (IsOwnedByEngine(order.ClientOrderId))
                return (null, state);

            if (order.Status == SharedOrderStatus.Filled)
                return ClassifySpotFill(groupId, masterAccountId, order, state, timestamp);

            if (!order.IsTriggerOrder)
                return (null, state);

            return ClassifySpotTriggerOrder(groupId, masterAccountId, order, state, timestamp);
        }

        private static (MasterEvent?, MasterTrackingState) ClassifySpotFill(int groupId, int masterAccountId, SharedSpotOrder order, MasterTrackingState state, DateTime timestamp)
        {
            var qty = GetQuantity(order.QuantityFilled);
            var price = order.AveragePrice ?? order.OrderPrice ?? 0m;

            if (order.Side == SharedOrderSide.Buy)
            {
                var newState = state with { SpotPositions = state.SpotPositions.SetItem(order.Symbol, new SpotPositionState(price, qty)) };
                return (BuildEvent(groupId, masterAccountId, order.Symbol, order.SharedSymbol, MasterEventType.EntryFilled, qty, price, order.OrderId, timestamp, order), newState);
            }

            var exitState = state with { SpotPositions = state.SpotPositions.Remove(order.Symbol) };
            return (BuildEvent(groupId, masterAccountId, order.Symbol, order.SharedSymbol, MasterEventType.ExitFilled, qty, price, order.OrderId, timestamp, order), exitState);
        }

        private static (MasterEvent?, MasterTrackingState) ClassifySpotTriggerOrder(int groupId, int masterAccountId, SharedSpotOrder order, MasterTrackingState state, DateTime timestamp)
        {
            // Long-only v1: a Buy-side trigger order can't be a TP/SL of a tracked long position.
            if (order.Side != SharedOrderSide.Sell)
                return (null, state);

            if (!state.SpotPositions.TryGetValue(order.Symbol, out var position))
                return (null, state);

            if (order.TriggerPrice == null)
                return (null, state);

            var triggerPrice = order.TriggerPrice.Value;
            var isTp = triggerPrice > position.EntryPrice;
            var qty = GetQuantity(order.OrderQuantity);

            if (order.Status == SharedOrderStatus.Canceled)
            {
                if (!state.TrackedTriggerOrders.TryGetValue(order.OrderId, out var tracked))
                    return (null, state);

                var eventType = tracked.IsTp ? MasterEventType.TpCancelled : MasterEventType.SlCancelled;
                var newState = state with { TrackedTriggerOrders = state.TrackedTriggerOrders.Remove(order.OrderId) };
                return (BuildEvent(groupId, masterAccountId, order.Symbol, order.SharedSymbol, eventType, qty, triggerPrice, order.OrderId, timestamp, order), newState);
            }

            if (order.Status != SharedOrderStatus.Open)
                return (null, state);

            if (!state.TrackedTriggerOrders.TryGetValue(order.OrderId, out var existing))
            {
                var eventType = isTp ? MasterEventType.TpSet : MasterEventType.SlSet;
                var newState = state with { TrackedTriggerOrders = state.TrackedTriggerOrders.SetItem(order.OrderId, new TrackedTriggerOrder(isTp, triggerPrice)) };
                return (BuildEvent(groupId, masterAccountId, order.Symbol, order.SharedSymbol, eventType, qty, triggerPrice, order.OrderId, timestamp, order), newState);
            }

            if (existing.TriggerPrice == triggerPrice)
                return (null, state);

            var movedEventType = existing.IsTp ? MasterEventType.TpMoved : MasterEventType.SlMoved;
            var movedState = state with { TrackedTriggerOrders = state.TrackedTriggerOrders.SetItem(order.OrderId, existing with { TriggerPrice = triggerPrice }) };
            return (BuildEvent(groupId, masterAccountId, order.Symbol, order.SharedSymbol, movedEventType, qty, triggerPrice, order.OrderId, timestamp, order), movedState);
        }

        /// <summary>
        /// Classifies a Futures order update: Entry/Exit for a Filled order (futures TP/SL is never derived
        /// from orders, see ClassifyPositionDiff), or EntryOrderPlaced/Moved/Cancelled for a still-open or
        /// freshly-cancelled Limit entry order (Prompt 2.4) — see ClassifyFuturesEntryOrder.
        /// </summary>
        public static (MasterEvent? Event, MasterTrackingState State) ClassifyFuturesOrder(int groupId, int masterAccountId, SharedFuturesOrder order, MasterTrackingState state, DateTime timestamp)
        {
            if (IsOwnedByEngine(order.ClientOrderId))
                return (null, state);

            if (order.Status == SharedOrderStatus.Filled)
                return (ClassifyFuturesFill(groupId, masterAccountId, order, timestamp), state);

            return ClassifyFuturesEntryOrder(groupId, masterAccountId, order, state, timestamp);
        }

        private static MasterEvent ClassifyFuturesFill(int groupId, int masterAccountId, SharedFuturesOrder order, DateTime timestamp)
        {
            var qty = GetQuantity(order.QuantityFilled);
            var price = order.AveragePrice ?? order.OrderPrice ?? 0m;
            // IsCloseOrder is the primary signal, but confirmed (via decompiling Bybit.Net) that Bybit's
            // shared-API adapter never populates it - it's always null for every Bybit futures order, which
            // would silently misclassify every real close as a new EntryFilled. ReduceOnly is a safe
            // fallback: a reduce-only order can by definition never open a new position from flat, so
            // ReduceOnly == true is an unambiguous "this is an exit" signal on any exchange that sets it
            // (confirmed: Bybit does, via GetFuturesOrderAsync's BybitOrder.ReduceOnly mapping).
            var isExit = order.IsCloseOrder == true || order.ReduceOnly == true;
            var eventType = isExit ? MasterEventType.ExitFilled : MasterEventType.EntryFilled;

            // order.Side alone is ambiguous (a Buy both opens a Long and closes a Short) - derive which
            // position this fill actually belongs to: a non-reduce-only Buy opens Long / Sell opens Short;
            // a reduce-only Sell closes a Long / Buy closes a Short (the opposite of what opened it). Not
            // read from order.PositionSide - confirmed (decompiling Bybit.Net) that's only populated in
            // Hedge mode, which this codebase doesn't use (see SdkChildTradingClient's OneWay assumption).
            var positionSide = (order.Side == SharedOrderSide.Buy) == !isExit ? SharedPositionSide.Long : SharedPositionSide.Short;

            return BuildEvent(groupId, masterAccountId, order.Symbol, order.SharedSymbol, eventType, qty, price, order.OrderId, timestamp, order, positionSide: positionSide);
        }

        /// <summary>
        /// Prompt 2.4: classifies a still-open (not yet filled) or freshly-cancelled non-reduceOnly Limit
        /// entry order into EntryOrderPlaced/Moved/Cancelled, keyed by OrderId in
        /// MasterTrackingState.TrackedEntryOrders (same diff-against-tracked-state pattern
        /// ClassifySpotTriggerOrder already uses for Spot TP/SL) — so it can be mirrored/adjusted/cancelled
        /// on the Child before it ever fills, not just replicated after the fact like ClassifyFuturesFill.
        /// Reduce-only open orders are ignored (TP/SL/exit territory, not entries - Bybit's TP/SL is
        /// position-based, see ClassifyPositionDiff, not a separate order anyway). Conditional/trigger entry
        /// orders are a distinct SharedApis concept (IFuturesTriggerOrderRestClient) and out of scope here -
        /// only plain Limit orders are tracked.
        /// </summary>
        private static (MasterEvent?, MasterTrackingState) ClassifyFuturesEntryOrder(int groupId, int masterAccountId, SharedFuturesOrder order, MasterTrackingState state, DateTime timestamp)
        {
            if (order.ReduceOnly == true || order.IsCloseOrder == true)
                return (null, state);

            if (order.OrderType != SharedOrderType.Limit)
                return (null, state);

            var qty = GetQuantity(order.OrderQuantity);
            var price = order.OrderPrice ?? 0m;
            // ReduceOnly/IsCloseOrder are already filtered out above, so this is always an opening order -
            // Buy opens Long, Sell opens Short.
            var positionSide = order.Side == SharedOrderSide.Buy ? SharedPositionSide.Long : SharedPositionSide.Short;

            if (order.Status == SharedOrderStatus.Canceled)
            {
                if (!state.TrackedEntryOrders.ContainsKey(order.OrderId))
                    return (null, state); // never tracked as open (e.g. added after the fact, or an order type we don't track) - nothing to report

                var newState = state with { TrackedEntryOrders = state.TrackedEntryOrders.Remove(order.OrderId) };
                return (BuildEvent(groupId, masterAccountId, order.Symbol, order.SharedSymbol, MasterEventType.EntryOrderCancelled, qty, price, order.OrderId, timestamp, order, positionSide: positionSide), newState);
            }

            if (order.Status != SharedOrderStatus.Open)
                return (null, state);

            if (!state.TrackedEntryOrders.TryGetValue(order.OrderId, out var existing))
            {
                var newState = state with { TrackedEntryOrders = state.TrackedEntryOrders.SetItem(order.OrderId, new TrackedEntryOrder(price, qty)) };
                return (BuildEvent(groupId, masterAccountId, order.Symbol, order.SharedSymbol, MasterEventType.EntryOrderPlaced, qty, price, order.OrderId, timestamp, order, positionSide: positionSide), newState);
            }

            if (existing.Price == price && existing.Qty == qty)
                return (null, state); // unchanged - a repeated snapshot of the same still-open order

            var movedState = state with { TrackedEntryOrders = state.TrackedEntryOrders.SetItem(order.OrderId, new TrackedEntryOrder(price, qty)) };
            return (BuildEvent(groupId, masterAccountId, order.Symbol, order.SharedSymbol, MasterEventType.EntryOrderMoved, qty, price, order.OrderId, timestamp, order, positionSide: positionSide), movedState);
        }

        /// <summary>
        /// Derives futures TP/SL events, and — independent of ClassifyFuturesOrder's order-fill-based exit
        /// detection — an ExitFilled event whenever a previously non-zero position size drops to zero, by
        /// diffing consecutive SharedPosition snapshots (native TakeProfitPrice/StopLossPrice/PositionSize
        /// fields) — no direction math needed, this works identically for Long and Short. Keyed by
        /// "{Symbol}|{PositionSide}" to support hedge-mode accounts with simultaneous Long+Short positions on
        /// the same symbol.
        ///
        /// The size-based exit path exists so a close is detected regardless of *why* it happened (TP, SL,
        /// trailing-stop, manual close, liquidation, ADL) instead of depending solely on classifying a
        /// specific order fill — but verified (by reading CryptoExchange.Net's PositionTracker.
        /// HandleUpdateAsync) to be structurally unreachable for Bybit specifically: it only ever synthesizes
        /// a PositionSize=0 update — on the websocket push AND on its own 30s REST backup poll, since both go
        /// through that same method — when WebsocketPositionUpdatesAreFullSnapshots is true, which Bybit.Net
        /// sets to false. For Bybit, PositionReconciliationService's independent REST snapshot (not routed
        /// through this tracker at all) is the mechanism that actually catches a close with no attributable
        /// order — e.g. liquidation/ADL. This branch is kept anyway, exchange-agnostically, for any SDK
        /// adapter where that flag is true and a genuine zero-size push/poll update does arrive, and is
        /// exercised directly by unit tests feeding a synthetic zero-size SharedPosition.
        /// </summary>
        public static (IReadOnlyList<MasterEvent> Events, MasterTrackingState State) ClassifyPositionDiff(int groupId, int masterAccountId, SharedPosition current, MasterTrackingState state, DateTime timestamp)
        {
            var key = $"{current.Symbol}|{current.PositionSide}";
            state.LastKnownPositions.TryGetValue(key, out var previous);

            var events = new List<MasterEvent>();

            if (previous != null && previous.PositionSize != 0 && current.PositionSize == 0)
            {
                // Unlike the bare "key" used for TpSet/SlSet/etc. below, this id folds in the position's own
                // UpdateTime (falling back to the processing timestamp if the exchange doesn't supply one):
                // a redelivery of the *same* close after a restart-catchup must still dedup away via
                // ProcessedMasterEvents (same UpdateTime -> same id), but a genuinely later close of the same
                // symbol/side (re-entered and closed again) must NOT collide with the first one's dedup row -
                // it would otherwise be silently and permanently dropped by MasterTrackerService.HandleEventAsync.
                var exitEventId = $"{key}|{(current.UpdateTime ?? timestamp):O}";
                events.Add(BuildEvent(groupId, masterAccountId, current.Symbol, current.SharedSymbol, MasterEventType.ExitFilled, previous.PositionSize, current.AverageOpenPrice ?? previous.AverageOpenPrice ?? 0m, exitEventId, timestamp, current, positionSide: current.PositionSide));
            }

            AppendDiffEvent(events, groupId, masterAccountId, current, key, NormalizePrice(previous?.TakeProfitPrice), NormalizePrice(current.TakeProfitPrice), isTp: true, timestamp);
            AppendDiffEvent(events, groupId, masterAccountId, current, key, NormalizePrice(previous?.StopLossPrice), NormalizePrice(current.StopLossPrice), isTp: false, timestamp);

            // Defensive copy ("with {}" - SharedPosition is a record, this is a shallow clone), NOT the raw
            // `current` reference: confirmed live and by decompiling CryptoExchange.Net's PositionTracker
            // that it mutates the SAME SharedPosition instance in place on every subsequent poll/push
            // (Update() assigns directly onto the tracked object rather than replacing it, and the exact
            // instance we're handed here as `current` IS that tracked object, not a copy). Storing the raw
            // reference here meant the "previous" snapshot silently mutated itself to match "current" before
            // the NEXT diff ever ran - previous.TakeProfitPrice == current.TakeProfitPrice by the time
            // AppendDiffEvent runs, because they'd become the same object - so exactly one TpSet/SlSet fired
            // per position ever, and no TpMoved/SlMoved/TpCancelled/SlCancelled ever fired again, confirmed
            // live across multiple symbols/positions. Every field compared above is a value type or an
            // effectively-immutable reference (SharedSymbol), so a shallow clone is a fully safe snapshot.
            var newState = state with { LastKnownPositions = state.LastKnownPositions.SetItem(key, current with { }) };
            return (events, newState);
        }

        /// <summary>
        /// Builds the persisted dedup key for a MasterEvent. TpMoved/SlMoved must include the price —
        /// otherwise a second, different move on the same order would be wrongly suppressed as "already seen".
        /// </summary>
        public static string BuildDedupKey(MasterEvent evt) => evt.Type switch
        {
            MasterEventType.TpMoved or MasterEventType.SlMoved or MasterEventType.EntryOrderMoved => $"{evt.ExchangeOrderId}:{evt.Type}:{evt.Price:0.00000000}:{evt.Qty:0.00000000}",
            _ => $"{evt.ExchangeOrderId}:{evt.Type}"
        };

        /// <summary>
        /// Some exchanges (confirmed: Bybit) report TakeProfitPrice/StopLossPrice as 0 rather than null when
        /// no TP/SL is set (e.g. the very first, flat position snapshot after a tracking session starts).
        /// Without this, a fresh session would spuriously emit TpSet/SlSet at Price=0 on startup. Treat
        /// zero-or-below the same as "not set".
        /// </summary>
        /// <summary>Internal, not private: also used by PositionReconciliationService.ReconcileTpSlAsync, which needs the exact same "0 means unset" convention when deriving the desired Child TP/SL straight from the Master's live position.</summary>
        internal static decimal? NormalizePrice(decimal? price) => price is null or <= 0m ? null : price;

        private static void AppendDiffEvent(List<MasterEvent> events, int groupId, int masterAccountId, SharedPosition position, string exchangeOrderId, decimal? oldPrice, decimal? newPrice, bool isTp, DateTime timestamp)
        {
            if (oldPrice == newPrice)
                return;

            MasterEventType type;
            if (oldPrice == null)
                type = isTp ? MasterEventType.TpSet : MasterEventType.SlSet;
            else if (newPrice == null)
                type = isTp ? MasterEventType.TpCancelled : MasterEventType.SlCancelled;
            else
                type = isTp ? MasterEventType.TpMoved : MasterEventType.SlMoved;

            events.Add(BuildEvent(groupId, masterAccountId, position.Symbol, position.SharedSymbol, type, position.PositionSize, newPrice ?? oldPrice ?? 0m, exchangeOrderId, timestamp, position, masterEntryPrice: position.AverageOpenPrice, positionSide: position.PositionSide));
        }

        private static bool IsOwnedByEngine(string? clientOrderId)
            // Neither prefix exists in the codebase yet: "CPY-" is a forward reference to US-4's not-yet-built
            // CopyOrderIds scheme, "MKO-" to an external/nonexistent "bot framework". Filtered defensively anyway.
            => clientOrderId != null && (clientOrderId.StartsWith("CPY-", StringComparison.Ordinal) || clientOrderId.StartsWith("MKO-", StringComparison.Ordinal));

        private static decimal GetQuantity(SharedOrderQuantity? quantity)
            => quantity?.QuantityInBaseAsset ?? quantity?.QuantityInContracts ?? quantity?.QuantityInQuoteAsset ?? 0m;

        private static MasterEvent BuildEvent(int groupId, int masterAccountId, string symbol, SharedSymbol? sharedSymbol, MasterEventType type, decimal qty, decimal price, string exchangeOrderId, DateTime timestamp, object raw, decimal? masterEntryPrice = null, SharedPositionSide positionSide = SharedPositionSide.Long)
            => new MasterEvent
            {
                GroupId = groupId,
                MasterAccountId = masterAccountId,
                Symbol = symbol,
                // SharedSymbol is documented as nullable ("only filled when GetSpotSymbolsAsync/GetFuturesSymbolsAsync
                // has been called previously") but is reliably populated for tracker-sourced orders in practice
                // (confirmed: the SDK's own SpotOrderTracker dereferences it without a null-check internally).
                // Defensive empty-string fallback here regardless, so a rare gap fails closed downstream
                // (VolumeCalculator rejects on an empty base/quote) rather than throwing.
                BaseAsset = sharedSymbol?.BaseAsset ?? string.Empty,
                QuoteAsset = sharedSymbol?.QuoteAsset ?? string.Empty,
                Type = type,
                Qty = qty,
                Price = price,
                ExchangeOrderId = exchangeOrderId,
                Timestamp = timestamp,
                RawJson = JsonSerializer.Serialize(raw, raw.GetType(), _jsonOptions),
                MasterEntryPrice = masterEntryPrice,
                PositionSide = positionSide
            };
    }
}
