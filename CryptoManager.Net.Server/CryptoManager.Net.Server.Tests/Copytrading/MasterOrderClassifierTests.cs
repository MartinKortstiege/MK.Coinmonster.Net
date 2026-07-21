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

        private static SharedFuturesOrder FuturesOrder(string orderId, SharedOrderStatus status, bool? isCloseOrder, string symbol = "BTCUSDT", string? clientOrderId = null)
            => new SharedFuturesOrder(null, symbol, orderId, SharedOrderType.Market, SharedOrderSide.Buy, status, _now) { IsCloseOrder = isCloseOrder, ClientOrderId = clientOrderId };

        private static SharedPosition Position(string symbol, SharedPositionSide side, decimal size, decimal? tp = null, decimal? sl = null)
            => new SharedPosition(null, symbol, size, _now) { PositionSide = side, TakeProfitPrice = tp, StopLossPrice = sl };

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
            var evt = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, _now);
            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.EntryFilled));
        }

        [Test]
        public void ClassifyFuturesOrder_CloseOrder_ProducesExitFilled()
        {
            var order = FuturesOrder("12", SharedOrderStatus.Filled, isCloseOrder: true);
            var evt = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, _now);
            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.ExitFilled));
        }

        [Test]
        public void ClassifyFuturesOrder_UnknownCloseFlag_TreatedAsEntryFilled()
        {
            var order = FuturesOrder("13", SharedOrderStatus.Filled, isCloseOrder: null);
            var evt = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, _now);
            Assert.That(evt!.Type, Is.EqualTo(MasterEventType.EntryFilled));
        }

        [Test]
        public void ClassifyFuturesOrder_EngineOwnedClientOrderId_Ignored()
        {
            var order = FuturesOrder("14", SharedOrderStatus.Filled, isCloseOrder: false, clientOrderId: "CPY-abc-E1");
            var evt = MasterOrderClassifier.ClassifyFuturesOrder(1, 2, order, _now);
            Assert.That(evt, Is.Null);
        }

        [Test]
        public void ClassifyPositionDiff_TakeProfitNullToValue_ProducesTpSet()
        {
            var current = Position("BTCUSDT", SharedPositionSide.Long, 1m, tp: 120m);
            var (events, _) = MasterOrderClassifier.ClassifyPositionDiff(1, 2, current, MasterTrackingState.Empty, _now);
            Assert.That(events.Single().Type, Is.EqualTo(MasterEventType.TpSet));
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
