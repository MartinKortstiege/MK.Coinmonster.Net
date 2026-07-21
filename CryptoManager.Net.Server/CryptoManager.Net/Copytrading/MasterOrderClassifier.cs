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
        /// Classifies a Futures order update for Entry/Exit only — futures TP/SL is never derived from
        /// orders, see ClassifyPositionDiff.
        /// </summary>
        public static MasterEvent? ClassifyFuturesOrder(int groupId, int masterAccountId, SharedFuturesOrder order, DateTime timestamp)
        {
            if (IsOwnedByEngine(order.ClientOrderId))
                return null;

            if (order.Status != SharedOrderStatus.Filled)
                return null;

            var qty = GetQuantity(order.QuantityFilled);
            var price = order.AveragePrice ?? order.OrderPrice ?? 0m;
            // IsCloseOrder == null is treated as "not a close" (EntryFilled). Documented caveat: an exchange
            // integration that never populates this field on genuine reduce-only closes would misclassify
            // them as entries; no better native signal exists in the shared model.
            var eventType = order.IsCloseOrder == true ? MasterEventType.ExitFilled : MasterEventType.EntryFilled;

            return BuildEvent(groupId, masterAccountId, order.Symbol, order.SharedSymbol, eventType, qty, price, order.OrderId, timestamp, order);
        }

        /// <summary>
        /// Derives futures TP/SL events by diffing consecutive SharedPosition snapshots (native TakeProfitPrice/
        /// StopLossPrice fields) — no direction math needed, this works identically for Long and Short.
        /// Keyed by "{Symbol}|{PositionSide}" to support hedge-mode accounts with simultaneous Long+Short
        /// positions on the same symbol.
        /// </summary>
        public static (IReadOnlyList<MasterEvent> Events, MasterTrackingState State) ClassifyPositionDiff(int groupId, int masterAccountId, SharedPosition current, MasterTrackingState state, DateTime timestamp)
        {
            var key = $"{current.Symbol}|{current.PositionSide}";
            state.LastKnownPositions.TryGetValue(key, out var previous);

            var events = new List<MasterEvent>();
            AppendDiffEvent(events, groupId, masterAccountId, current, key, previous?.TakeProfitPrice, current.TakeProfitPrice, isTp: true, timestamp);
            AppendDiffEvent(events, groupId, masterAccountId, current, key, previous?.StopLossPrice, current.StopLossPrice, isTp: false, timestamp);

            var newState = state with { LastKnownPositions = state.LastKnownPositions.SetItem(key, current) };
            return (events, newState);
        }

        /// <summary>
        /// Builds the persisted dedup key for a MasterEvent. TpMoved/SlMoved must include the price —
        /// otherwise a second, different move on the same order would be wrongly suppressed as "already seen".
        /// </summary>
        public static string BuildDedupKey(MasterEvent evt) => evt.Type switch
        {
            MasterEventType.TpMoved or MasterEventType.SlMoved => $"{evt.ExchangeOrderId}:{evt.Type}:{evt.Price:0.00000000}",
            _ => $"{evt.ExchangeOrderId}:{evt.Type}"
        };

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

            events.Add(BuildEvent(groupId, masterAccountId, position.Symbol, position.SharedSymbol, type, position.PositionSize, newPrice ?? oldPrice ?? 0m, exchangeOrderId, timestamp, position));
        }

        private static bool IsOwnedByEngine(string? clientOrderId)
            // Neither prefix exists in the codebase yet: "CPY-" is a forward reference to US-4's not-yet-built
            // CopyOrderIds scheme, "MKO-" to an external/nonexistent "bot framework". Filtered defensively anyway.
            => clientOrderId != null && (clientOrderId.StartsWith("CPY-", StringComparison.Ordinal) || clientOrderId.StartsWith("MKO-", StringComparison.Ordinal));

        private static decimal GetQuantity(SharedOrderQuantity? quantity)
            => quantity?.QuantityInBaseAsset ?? quantity?.QuantityInContracts ?? quantity?.QuantityInQuoteAsset ?? 0m;

        private static MasterEvent BuildEvent(int groupId, int masterAccountId, string symbol, SharedSymbol? sharedSymbol, MasterEventType type, decimal qty, decimal price, string exchangeOrderId, DateTime timestamp, object raw)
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
                RawJson = JsonSerializer.Serialize(raw, raw.GetType(), _jsonOptions)
            };
    }
}
