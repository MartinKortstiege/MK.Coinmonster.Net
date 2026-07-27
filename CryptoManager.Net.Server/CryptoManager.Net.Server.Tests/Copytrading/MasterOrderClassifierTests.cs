using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class MasterOrderClassifierTests
    {
        private static readonly DateTime _now = DateTime.UtcNow;

        private static SharedSpotOrder SpotOrder(string orderId, SharedOrderSide side, SharedOrderStatus status, string symbol = "BTCUSDT", string? clientOrderId = null)
            => new SharedSpotOrder(null, symbol, orderId, SharedOrderType.Limit, side, status, _now) { ClientOrderId = clientOrderId };

        private static SharedFuturesOrder FuturesOrder(string orderId, SharedOrderStatus status, bool? isCloseOrder, string symbol = "BTCUSDT", string? clientOrderId = null, bool? reduceOnly = null, SharedOrderSide side = SharedOrderSide.Buy)
            => new SharedFuturesOrder(null, symbol, orderId, SharedOrderType.Market, side, status, _now) { IsCloseOrder = isCloseOrder, ReduceOnly = reduceOnly, ClientOrderId = clientOrderId };

        private static SharedFuturesOrder FuturesLimitEntryOrder(string orderId, SharedOrderStatus status, decimal price, decimal qty, string symbol = "BTCUSDT", string? clientOrderId = null, bool? reduceOnly = null, SharedOrderSide side = SharedOrderSide.Buy)
            => new SharedFuturesOrder(null, symbol, orderId, SharedOrderType.Limit, side, status, _now)
            {
                OrderPrice = price,
                OrderQuantity = new SharedOrderQuantity(baseAssetQuantity: qty),
                ReduceOnly = reduceOnly,
                ClientOrderId = clientOrderId
            };

        private static SharedPosition Position(string symbol, SharedPositionSide side, decimal size, decimal? tp = null, decimal? sl = null, DateTime? updateTime = null, decimal? averageOpenPrice = null)
            => new SharedPosition(null, symbol, size, updateTime ?? _now) { PositionSide = side, TakeProfitPrice = tp, StopLossPrice = sl, AverageOpenPrice = averageOpenPrice };

        // --- Spot ---

        [Test]
        public void ClassifySpotOrder_BuyFilled_ProducesEntryFilledAndTracksPosition()
        {
            var order = SpotOrder("1", SharedOrderSide.Buy, SharedOrderStatus.Filled);
            order.QuantityFilled = new SharedOrderQuantity(baseAssetQuantity: 1.5m);
            order.AveragePrice = 100m;

            var (evt, state) = MasterOrderClassifier.ClassifySpotOrder(1, 2, order, MasterTrackingState.Empty, _now);

            Assert.That(evt, Is.Not.Null);
            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.EntryFilled));
            Assert.That(evt.Qty, Is.EqualTo(1.5m));
            Assert.That(evt.Price, Is.EqualTo(100m));
            Assert.That(state.SpotPositions["BTCUSDT"].EntryPrice, Is.EqualTo(100m));
        }

        [Test]
        public void ClassifySpotOrder_SellFilled_ProducesExitFilledAndClearsPosition()
        {
            var state = MasterTrackingState.Empty with { SpotPositions = MasterTrackingState.Empty.SpotPositions.SetItem("BTCUSDT", new SpotPositionState(100m, 1.5m)) };
            var order = SpotOrder("2", SharedOrderSide.Sell, SharedOrderStatus.Filled);
            order.QuantityFilled = new SharedOrderQuantity(baseAssetQuantity: 1.5m);
            order.AveragePrice = 110m;

            var (evt, newState) = MasterOrderClassifier.ClassifySpotOrder(1, 2, order, state, _now);

            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.ExitFilled));
            Assert.That(newState.SpotPositions.ContainsKey("BTCUSDT"), Is.False);
        }

        [Test]
        public void ClassifySpotOrder_SellTriggerAboveEntry_ProducesTpSet()
        {
            var state = MasterTrackingState.Empty with { SpotPositions = MasterTrackingState.Empty.SpotPositions.SetItem("BTCUSDT", new SpotPositionState(100m, 1.5m)) };
            var order = SpotOrder("3", SharedOrderSide.Sell, SharedOrderStatus.Open);
            order.IsTriggerOrder = true;
            order.TriggerPrice = 120m;

            var (evt, newState) = MasterOrderClassifier.ClassifySpotOrder(1, 2, order, state, _now);

            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.TpSet));
            Assert.That(newState.TrackedTriggerOrders["3"].IsTp, Is.True);
        }

        [Test]
        public void ClassifySpotOrder_SellTriggerBelowEntry_ProducesSlSet()
        {
            var state = MasterTrackingState.Empty with { SpotPositions = MasterTrackingState.Empty.SpotPositions.SetItem("BTCUSDT", new SpotPositionState(100m, 1.5m)) };
            var order = SpotOrder("4", SharedOrderSide.Sell, SharedOrderStatus.Open);
            order.IsTriggerOrder = true;
            order.TriggerPrice = 90m;

            var (evt, newState) = MasterOrderClassifier.ClassifySpotOrder(1, 2, order, state, _now);

            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.SlSet));
            Assert.That(newState.TrackedTriggerOrders["4"].IsTp, Is.False);
        }

        [Test]
        public void ClassifySpotOrder_TrackedTriggerPriceChanges_ProducesTpMoved()
        {
            var state = MasterTrackingState.Empty with
            {
                SpotPositions = MasterTrackingState.Empty.SpotPositions.SetItem("BTCUSDT", new SpotPositionState(100m, 1.5m)),
                TrackedTriggerOrders = MasterTrackingState.Empty.TrackedTriggerOrders.SetItem("5", new TrackedTriggerOrder(true, 120m))
            };
            var order = SpotOrder("5", SharedOrderSide.Sell, SharedOrderStatus.Open);
            order.IsTriggerOrder = true;
            order.TriggerPrice = 125m;

            var (evt, newState) = MasterOrderClassifier.ClassifySpotOrder(1, 2, order, state, _now);

            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.TpMoved));
            Assert.That(newState.TrackedTriggerOrders["5"].TriggerPrice, Is.EqualTo(125m));
        }

        [Test]
        public void ClassifySpotOrder_TrackedTriggerCancelled_ProducesSlCancelled()
        {
            var state = MasterTrackingState.Empty with
            {
                SpotPositions = MasterTrackingState.Empty.SpotPositions.SetItem("BTCUSDT", new SpotPositionState(100m, 1.5m)),
                TrackedTriggerOrders = MasterTrackingState.Empty.TrackedTriggerOrders.SetItem("6", new TrackedTriggerOrder(false, 90m))
            };
            var order = SpotOrder("6", SharedOrderSide.Sell, SharedOrderStatus.Canceled);
            order.IsTriggerOrder = true;
            order.TriggerPrice = 90m;

            var (evt, newState) = MasterOrderClassifier.ClassifySpotOrder(1, 2, order, state, _now);

            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.SlCancelled));
            Assert.That(newState.TrackedTriggerOrders.ContainsKey("6"), Is.False);
        }

        [TestCase("CPY-abc123-E1")]
        [TestCase("MKO-xyz")]
        public void ClassifySpotOrder_EngineOwnedClientOrderId_NeverProducesEvent(string clientOrderId)
        {
            var filled = SpotOrder("7", SharedOrderSide.Buy, SharedOrderStatus.Filled, clientOrderId: clientOrderId);
            var (evt1, _) = MasterOrderClassifier.ClassifySpotOrder(1, 2, filled, MasterTrackingState.Empty, _now);
            Assert.That(evt1, Is.Null);

            var trigger = SpotOrder("8", SharedOrderSide.Sell, SharedOrderStatus.Open, clientOrderId: clientOrderId);
            trigger.IsTriggerOrder = true;
            trigger.TriggerPrice = 90m;
            var stateWithPosition = MasterTrackingState.Empty with { SpotPositions = MasterTrackingState.Empty.SpotPositions.SetItem("BTCUSDT", new SpotPositionState(100m, 1m)) };
            var (evt2, _) = MasterOrderClassifier.ClassifySpotOrder(1, 2, trigger, stateWithPosition, _now);
            Assert.That(evt2, Is.Null);
        }

        [Test]
        public void ClassifySpotOrder_BuySideTriggerOrder_Ignored()
        {
            var state = MasterTrackingState.Empty with { SpotPositions = MasterTrackingState.Empty.SpotPositions.SetItem("BTCUSDT", new SpotPositionState(100m, 1.5m)) };
            var order = SpotOrder("9", SharedOrderSide.Buy, SharedOrderStatus.Open);
            order.IsTriggerOrder = true;
            order.TriggerPrice = 90m;

            var (evt, _) = MasterOrderClassifier.ClassifySpotOrder(1, 2, order, state, _now);

            Assert.That(evt, Is.Null);
        }

        [Test]
        public void ClassifySpotOrder_TriggerOrderWithNoTrackedPosition_Ignored()
        {
            var order = SpotOrder("10", SharedOrderSide.Sell, SharedOrderStatus.Open);
            order.IsTriggerOrder = true;
            order.TriggerPrice = 90m;

            var (evt, _) = MasterOrderClassifier.ClassifySpotOrder(1, 2, order, MasterTrackingState.Empty, _now);

            Assert.That(evt, Is.Null);
        }

        // --- Futures ---

        [Test]
        public void ClassifyFuturesOrder_NotCloseOrder_ProducesEntryFilled()
        {
            var order = FuturesOrder("11", SharedOrderStatus.Filled, isCloseOrder: false);
            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);
            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.EntryFilled));
        }

        [Test]
        public void ClassifyFuturesOrder_CloseOrder_ProducesExitFilled()
        {
            var order = FuturesOrder("12", SharedOrderStatus.Filled, isCloseOrder: true);
            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);
            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.ExitFilled));
        }

        [Test]
        public void ClassifyFuturesOrder_UnknownCloseFlag_TreatedAsEntryFilled()
        {
            var order = FuturesOrder("13", SharedOrderStatus.Filled, isCloseOrder: null);
            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);
            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.EntryFilled));
        }

        [Test]
        public void ClassifyFuturesOrder_ReduceOnlyWithNullIsCloseOrder_ProducesExitFilled()
        {
            // Confirmed via decompiling Bybit.Net: it never populates SharedFuturesOrder.IsCloseOrder (always
            // null), but does populate ReduceOnly - this is the fallback signal that makes Bybit futures
            // exits classify correctly.
            var order = FuturesOrder("15", SharedOrderStatus.Filled, isCloseOrder: null, reduceOnly: true);
            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);
            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.ExitFilled));
        }

        [Test]
        public void ClassifyFuturesOrder_EngineOwnedClientOrderId_Ignored()
        {
            var order = FuturesOrder("14", SharedOrderStatus.Filled, isCloseOrder: false, clientOrderId: "CPY-abc-E1");
            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);
            Assert.That(evt, Is.Null);
        }

        // --- Short-side classification (a Buy/Sell fill alone is ambiguous - PositionSide disambiguates) ---

        [Test]
        public void ClassifyFuturesOrder_BuyNotReduceOnly_ProducesEntryFilledWithLongPositionSide()
        {
            var order = FuturesOrder("30", SharedOrderStatus.Filled, isCloseOrder: false, reduceOnly: false, side: SharedOrderSide.Buy);
            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);
            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.EntryFilled));
            Assert.That(evt.PositionSide, Is.EqualTo(SharedPositionSide.Long));
        }

        [Test]
        public void ClassifyFuturesOrder_SellNotReduceOnly_ProducesEntryFilledWithShortPositionSide()
        {
            // Opening a Short: a plain (non-reduce-only) Sell, exactly what a Master "open Short" produces.
            var order = FuturesOrder("31", SharedOrderStatus.Filled, isCloseOrder: false, reduceOnly: false, side: SharedOrderSide.Sell);
            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);
            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.EntryFilled));
            Assert.That(evt.PositionSide, Is.EqualTo(SharedPositionSide.Short));
        }

        [Test]
        public void ClassifyFuturesOrder_SellReduceOnly_ProducesExitFilledWithLongPositionSide()
        {
            // Closing a Long: a reduce-only Sell.
            var order = FuturesOrder("32", SharedOrderStatus.Filled, isCloseOrder: null, reduceOnly: true, side: SharedOrderSide.Sell);
            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);
            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.ExitFilled));
            Assert.That(evt.PositionSide, Is.EqualTo(SharedPositionSide.Long));
        }

        [Test]
        public void ClassifyFuturesOrder_BuyReduceOnly_ProducesExitFilledWithShortPositionSide()
        {
            // Closing a Short: a reduce-only Buy (covers), not an Entry - this is the exact case that used
            // to be misclassified as opening a new Long.
            var order = FuturesOrder("33", SharedOrderStatus.Filled, isCloseOrder: null, reduceOnly: true, side: SharedOrderSide.Buy);
            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);
            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.ExitFilled));
            Assert.That(evt.PositionSide, Is.EqualTo(SharedPositionSide.Short));
        }

        [Test]
        public void ClassifyFuturesOrder_NewOpenLimitSellOrder_ProducesEntryOrderPlacedWithShortPositionSide()
        {
            var order = FuturesLimitEntryOrder("34", SharedOrderStatus.Open, price: 50000m, qty: 1m, side: SharedOrderSide.Sell);
            var (evt, newState) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);

            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.EntryOrderPlaced));
            Assert.That(evt.PositionSide, Is.EqualTo(SharedPositionSide.Short));
            Assert.That(newState.TrackedEntryOrders["34"], Is.EqualTo(new TrackedEntryOrder(50000m, 1m)));
        }

        // --- Futures entry-order mirroring (Prompt 2.4) ---

        [Test]
        public void ClassifyFuturesOrder_NewOpenLimitOrder_ProducesEntryOrderPlaced()
        {
            var order = FuturesLimitEntryOrder("20", SharedOrderStatus.Open, price: 50000m, qty: 1m);
            var (evt, newState) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);

            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.EntryOrderPlaced));
            Assert.That(evt.Price, Is.EqualTo(50000m));
            Assert.That(evt.Qty, Is.EqualTo(1m));
            Assert.That(newState.TrackedEntryOrders["20"], Is.EqualTo(new TrackedEntryOrder(50000m, 1m)));
        }

        [Test]
        public void ClassifyFuturesOrder_TrackedOpenOrderRepeatedUnchanged_ProducesNoEvent()
        {
            var state = MasterTrackingState.Empty with { TrackedEntryOrders = MasterTrackingState.Empty.TrackedEntryOrders.SetItem("21", new TrackedEntryOrder(50000m, 1m)) };
            var order = FuturesLimitEntryOrder("21", SharedOrderStatus.Open, price: 50000m, qty: 1m);

            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, state, _now);

            Assert.That(evt, Is.Null);
        }

        [Test]
        public void ClassifyFuturesOrder_TrackedOpenOrderPriceChanged_ProducesEntryOrderMoved()
        {
            var state = MasterTrackingState.Empty with { TrackedEntryOrders = MasterTrackingState.Empty.TrackedEntryOrders.SetItem("22", new TrackedEntryOrder(50000m, 1m)) };
            var order = FuturesLimitEntryOrder("22", SharedOrderStatus.Open, price: 51000m, qty: 1m);

            var (evt, newState) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, state, _now);

            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.EntryOrderMoved));
            Assert.That(evt.Price, Is.EqualTo(51000m));
            Assert.That(newState.TrackedEntryOrders["22"].Price, Is.EqualTo(51000m));
        }

        [Test]
        public void ClassifyFuturesOrder_TrackedOpenOrderQuantityChanged_ProducesEntryOrderMoved()
        {
            var state = MasterTrackingState.Empty with { TrackedEntryOrders = MasterTrackingState.Empty.TrackedEntryOrders.SetItem("23", new TrackedEntryOrder(50000m, 1m)) };
            var order = FuturesLimitEntryOrder("23", SharedOrderStatus.Open, price: 50000m, qty: 2m);

            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, state, _now);

            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.EntryOrderMoved));
            Assert.That(evt.Qty, Is.EqualTo(2m));
        }

        [Test]
        public void ClassifyFuturesOrder_TrackedOrderCancelled_ProducesEntryOrderCancelledAndUntracks()
        {
            var state = MasterTrackingState.Empty with { TrackedEntryOrders = MasterTrackingState.Empty.TrackedEntryOrders.SetItem("24", new TrackedEntryOrder(50000m, 1m)) };
            var order = FuturesLimitEntryOrder("24", SharedOrderStatus.Canceled, price: 50000m, qty: 1m);

            var (evt, newState) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, state, _now);

            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.EntryOrderCancelled));
            Assert.That(newState.TrackedEntryOrders.ContainsKey("24"), Is.False);
        }

        [Test]
        public void ClassifyFuturesOrder_UntrackedOrderCancelled_ProducesNoEvent()
        {
            // Never seen as Open before (e.g. link/tracking started after the order was already placed) -
            // nothing to report cancelled.
            var order = FuturesLimitEntryOrder("25", SharedOrderStatus.Canceled, price: 50000m, qty: 1m);
            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);

            Assert.That(evt, Is.Null);
        }

        [Test]
        public void ClassifyFuturesOrder_OpenReduceOnlyOrder_Ignored()
        {
            // Reduce-only open orders are exit/TP-SL territory, not entries - see ClassifyFuturesEntryOrder's doc comment.
            var order = FuturesLimitEntryOrder("26", SharedOrderStatus.Open, price: 50000m, qty: 1m, reduceOnly: true);
            var (evt, _) = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, MasterTrackingState.Empty, _now);

            Assert.That(evt, Is.Null);
        }

        [Test]
        public void BuildDedupKey_EntryOrderMovedToDifferentPrices_ProducesDistinctKeys()
        {
            var evt1 = new MasterEvent { GroupId = 1, ExchangeOrderId = "22", Type = MasterEventType.EntryOrderMoved, Price = 51000m, Qty = 1m };
            var evt2 = new MasterEvent { GroupId = 1, ExchangeOrderId = "22", Type = MasterEventType.EntryOrderMoved, Price = 52000m, Qty = 1m };

            Assert.That(MasterOrderClassifier.BuildDedupKey(evt1), Is.Not.EqualTo(MasterOrderClassifier.BuildDedupKey(evt2)));
        }

        [Test]
        public void ClassifyPositionDiff_TakeProfitNullToValue_ProducesTpSet()
        {
            var current = Position("BTCUSDT", SharedPositionSide.Long, 1m, tp: 120m);
            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, MasterTrackingState.Empty, _now);
            Assert.That(events.Single().Type, Is.EqualTo(MasterEventType.TpSet));
        }

        [Test]
        public void ClassifyPositionDiff_TakeProfitSet_PopulatesMasterEntryPriceFromAverageOpenPrice()
        {
            // Prompt 2.3: CopyTradeExecutor.HandleTpSlEventAsync needs the Master's own entry price to
            // translate an absolute trigger price into a percentage-of-entry offset for the Child.
            var current = Position("BTCUSDT", SharedPositionSide.Long, 1m, tp: 120m, averageOpenPrice: 100m);
            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, MasterTrackingState.Empty, _now);
            Assert.That(events.Single().MasterEntryPrice, Is.EqualTo(100m));
        }

        [Test]
        public void ClassifyPositionDiff_InitialFlatPositionWithZeroTpSl_ProducesNoEvents()
        {
            // Regression: Bybit reports TakeProfitPrice/StopLossPrice as 0 (not null) on the very first,
            // flat position snapshot after a tracking session starts. Observed live: this was spuriously
            // classified as TpSet/SlSet at Price=0 before NormalizePrice treated 0 the same as "not set".
            var current = Position("SOLUSDT", SharedPositionSide.Long, 0m, tp: 0m, sl: 0m);

            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, MasterTrackingState.Empty, _now);

            Assert.That(events, Is.Empty);
        }

        [Test]
        public void ClassifyPositionDiff_TakeProfitValueToZero_ProducesTpCancelled()
        {
            var state = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Long", Position("BTCUSDT", SharedPositionSide.Long, 1m, tp: 120m)) };
            var current = Position("BTCUSDT", SharedPositionSide.Long, 1m, tp: 0m);

            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, state, _now);

            Assert.That(events.Single().Type, Is.EqualTo(MasterEventType.TpCancelled));
        }

        [Test]
        public void ClassifyPositionDiff_TakeProfitValueToDifferentValue_ProducesTpMoved()
        {
            var state = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Long", Position("BTCUSDT", SharedPositionSide.Long, 1m, tp: 120m)) };
            var current = Position("BTCUSDT", SharedPositionSide.Long, 1m, tp: 130m);

            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, state, _now);

            Assert.That(events.Single().Type, Is.EqualTo(MasterEventType.TpMoved));
        }

        [Test]
        public void ClassifyPositionDiff_TakeProfitValueToNull_ProducesTpCancelled()
        {
            var state = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Long", Position("BTCUSDT", SharedPositionSide.Long, 1m, tp: 120m)) };
            var current = Position("BTCUSDT", SharedPositionSide.Long, 1m, tp: null);

            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, state, _now);

            Assert.That(events.Single().Type, Is.EqualTo(MasterEventType.TpCancelled));
        }

        [Test]
        public void ClassifyPositionDiff_StopLossNullToValue_ProducesSlSet()
        {
            var current = Position("BTCUSDT", SharedPositionSide.Long, 1m, sl: 90m);
            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, MasterTrackingState.Empty, _now);
            Assert.That(events.Single().Type, Is.EqualTo(MasterEventType.SlSet));
        }

        [Test]
        public void ClassifyPositionDiff_StopLossValueToDifferentValue_ProducesSlMoved()
        {
            var state = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Long", Position("BTCUSDT", SharedPositionSide.Long, 1m, sl: 90m)) };
            var current = Position("BTCUSDT", SharedPositionSide.Long, 1m, sl: 95m);

            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, state, _now);

            Assert.That(events.Single().Type, Is.EqualTo(MasterEventType.SlMoved));
        }

        [Test]
        public void ClassifyPositionDiff_StopLossValueToNull_ProducesSlCancelled()
        {
            var state = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Long", Position("BTCUSDT", SharedPositionSide.Long, 1m, sl: 90m)) };
            var current = Position("BTCUSDT", SharedPositionSide.Long, 1m, sl: null);

            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, state, _now);

            Assert.That(events.Single().Type, Is.EqualTo(MasterEventType.SlCancelled));
        }

        [Test]
        public void ClassifyPositionDiff_SameUnderlyingPositionInstanceMutatedBetweenCalls_StillDetectsTpMoved()
        {
            // Regression (confirmed live, no Moved/Cancelled event ever fired after the initial Set for any
            // symbol): CryptoExchange.Net's PositionTracker mutates the SAME SharedPosition instance in
            // place on every subsequent poll (Update() assigns directly onto the tracked object rather than
            // replacing it) - the object handed to ClassifyPositionDiff as `current` on a later call IS that
            // same instance, not a fresh one. If LastKnownPositions stored a raw reference to it instead of
            // a defensive copy, "previous" would silently mutate itself to match "current" before the next
            // diff ran, so oldPrice == newPrice and a genuine TpMoved would never be detected.
            var position = Position("BTCUSDT", SharedPositionSide.Long, 1m, tp: 120m);
            var (_, state) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, position, MasterTrackingState.Empty, _now);

            // Simulate the SDK tracker mutating the exact same instance in place, exactly like PositionTracker.Update does.
            position.TakeProfitPrice = 130m;

            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, position, state, _now);

            Assert.That(events.Single().Type, Is.EqualTo(MasterEventType.TpMoved));
        }

        [Test]
        public void ClassifyPositionDiff_ShortPosition_NoSpecialCasingNeeded()
        {
            // The diff logic is direction-agnostic: a Short position's TP/SL are still just native
            // TakeProfitPrice/StopLossPrice fields, diffed the same way as Long.
            var state = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Short", Position("BTCUSDT", SharedPositionSide.Short, 1m, tp: 90m, sl: 110m)) };
            var current = Position("BTCUSDT", SharedPositionSide.Short, 1m, tp: 85m, sl: 110m);

            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, state, _now);

            Assert.That(events.Single().Type, Is.EqualTo(MasterEventType.TpMoved));
        }

        [Test]
        public void ClassifyPositionDiff_SizeDropsToZero_ProducesExitFilled()
        {
            // The Position-update-based fallback close signal (Prompt 2.2): independent of
            // ClassifyFuturesOrder's order-fill classification, so a close is still detected even if no
            // matching order-fill event ever arrives at all (e.g. liquidation/ADL, or a dropped order-stream
            // frame) - on any exchange whose SDK adapter actually delivers a zero-size update here.
            var closedAt = _now.AddMinutes(5);
            var state = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Long", Position("BTCUSDT", SharedPositionSide.Long, 2m, tp: 120m, averageOpenPrice: 100m)) };
            var current = Position("BTCUSDT", SharedPositionSide.Long, 0m, updateTime: closedAt);

            var (events, newState) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, state, _now);

            var exitEvent = events.Single(x => x.Type == MasterEventType.ExitFilled);
            Assert.That(exitEvent.Qty, Is.EqualTo(2m)); // the size that was closed, not the (now zero) current size
            Assert.That(exitEvent.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(newState.LastKnownPositions["BTCUSDT|Long"].PositionSize, Is.EqualTo(0m));
        }

        [Test]
        public void ClassifyPositionDiff_SizeDropsToZero_AlsoProducesTpCancelled()
        {
            // A close naturally also clears whatever TP/SL was set - both events should be emitted, not just one.
            var state = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Long", Position("BTCUSDT", SharedPositionSide.Long, 1m, tp: 120m)) };
            var current = Position("BTCUSDT", SharedPositionSide.Long, 0m);

            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, state, _now);

            Assert.That(events.Select(x => x.Type), Is.EquivalentTo(new[] { MasterEventType.ExitFilled, MasterEventType.TpCancelled }));
        }

        [Test]
        public void ClassifyPositionDiff_ShortSizeDropsToZero_ProducesExitFilledWithShortPositionSide()
        {
            var state = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Short", Position("BTCUSDT", SharedPositionSide.Short, 2m, averageOpenPrice: 100m)) };
            var current = Position("BTCUSDT", SharedPositionSide.Short, 0m);

            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, state, _now);

            var exitEvent = events.Single(x => x.Type == MasterEventType.ExitFilled);
            Assert.That(exitEvent.PositionSide, Is.EqualTo(SharedPositionSide.Short));
        }

        [Test]
        public void ClassifyPositionDiff_PartialSizeReduction_DoesNotProduceExitFilled()
        {
            // A partial close (size shrinks but stays non-zero) must not be misclassified as a full exit.
            var state = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Long", Position("BTCUSDT", SharedPositionSide.Long, 2m)) };
            var current = Position("BTCUSDT", SharedPositionSide.Long, 1m);

            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, state, _now);

            Assert.That(events.Any(x => x.Type == MasterEventType.ExitFilled), Is.False);
        }

        [Test]
        public void ClassifyPositionDiff_AlreadyFlat_NoSpuriousExitFilledOnRepeatedZeroUpdates()
        {
            var state = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Long", Position("BTCUSDT", SharedPositionSide.Long, 0m)) };
            var current = Position("BTCUSDT", SharedPositionSide.Long, 0m);

            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, state, _now);

            Assert.That(events.Any(x => x.Type == MasterEventType.ExitFilled), Is.False);
        }

        [Test]
        public void ClassifyPositionDiff_SizeDropsToZero_RedeliveredWithSameUpdateTime_ProducesIdenticalDedupKey()
        {
            // Same underlying close, redelivered (e.g. a restart-catchup poll) - the exchange-provided
            // UpdateTime is unchanged, so this must dedup away via ProcessedMasterEvents, not double-publish.
            var closedAt = _now.AddMinutes(5);
            var state = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Long", Position("BTCUSDT", SharedPositionSide.Long, 1m)) };

            var (firstEvents, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, Position("BTCUSDT", SharedPositionSide.Long, 0m, updateTime: closedAt), state, _now);
            var (secondEvents, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, Position("BTCUSDT", SharedPositionSide.Long, 0m, updateTime: closedAt), state, _now.AddSeconds(1));

            Assert.That(MasterOrderClassifier.BuildDedupKey(firstEvents.Single(x => x.Type == MasterEventType.ExitFilled)),
                Is.EqualTo(MasterOrderClassifier.BuildDedupKey(secondEvents.Single(x => x.Type == MasterEventType.ExitFilled))));
        }

        [Test]
        public void ClassifyPositionDiff_SymbolReenteredAndClosedAgain_ProducesDistinctDedupKeyFromFirstClose()
        {
            // A second, genuinely later close of the same symbol/side must NOT collide with the first
            // close's dedup row - otherwise MasterTrackerService.HandleEventAsync would silently and
            // permanently suppress it as "already processed".
            var firstClose = _now.AddMinutes(5);
            var secondClose = _now.AddHours(1);

            var openState = MasterTrackingState.Empty with { LastKnownPositions = MasterTrackingState.Empty.LastKnownPositions.SetItem("BTCUSDT|Long", Position("BTCUSDT", SharedPositionSide.Long, 1m)) };
            var (firstCloseEvents, afterFirstClose) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, Position("BTCUSDT", SharedPositionSide.Long, 0m, updateTime: firstClose), openState, _now);

            // Master re-enters (a fresh non-zero snapshot for the same key) then closes again later.
            var (_, afterReentry) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, Position("BTCUSDT", SharedPositionSide.Long, 1m), afterFirstClose, _now);
            var (secondCloseEvents, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, Position("BTCUSDT", SharedPositionSide.Long, 0m, updateTime: secondClose), afterReentry, _now);

            var firstKey = MasterOrderClassifier.BuildDedupKey(firstCloseEvents.Single(x => x.Type == MasterEventType.ExitFilled));
            var secondKey = MasterOrderClassifier.BuildDedupKey(secondCloseEvents.Single(x => x.Type == MasterEventType.ExitFilled));

            Assert.That(firstKey, Is.Not.EqualTo(secondKey));
        }

        [Test]
        public void ClassifyPositionDiff_HedgeMode_LongAndShortDoNotCrossContaminate()
        {
            var state = MasterTrackingState.Empty;
            var (_, afterLong) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, Position("BTCUSDT", SharedPositionSide.Long, 1m, tp: 120m), state, _now);
            var (shortEvents, afterBoth) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, Position("BTCUSDT", SharedPositionSide.Short, 1m, tp: 90m), afterLong, _now);

            Assert.That(shortEvents.Single().Type, Is.EqualTo(MasterEventType.TpSet));
            Assert.That(afterBoth.LastKnownPositions.Keys, Is.EquivalentTo(new[] { "BTCUSDT|Long", "BTCUSDT|Short" }));
        }

        // --- BuildDedupKey ---

        [Test]
        public void BuildDedupKey_IdenticalEvent_ProducesIdenticalKey()
        {
            var evt = new MasterEvent { GroupId = 1, ExchangeOrderId = "1", Type = MasterEventType.EntryFilled, Price = 100m };
            Assert.That(MasterOrderClassifier.BuildDedupKey(evt), Is.EqualTo(MasterOrderClassifier.BuildDedupKey(evt)));
        }

        [Test]
        public void BuildDedupKey_TpMovedToDifferentPrices_ProducesDistinctKeys()
        {
            var evt1 = new MasterEvent { GroupId = 1, ExchangeOrderId = "1", Type = MasterEventType.TpMoved, Price = 120m };
            var evt2 = new MasterEvent { GroupId = 1, ExchangeOrderId = "1", Type = MasterEventType.TpMoved, Price = 125m };

            Assert.That(MasterOrderClassifier.BuildDedupKey(evt1), Is.Not.EqualTo(MasterOrderClassifier.BuildDedupKey(evt2)));
        }
    }
}
