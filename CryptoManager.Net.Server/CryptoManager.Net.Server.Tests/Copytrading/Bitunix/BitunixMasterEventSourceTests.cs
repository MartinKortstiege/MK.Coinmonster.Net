using Bitunix.Net.Enums;
using Bitunix.Net.Objects.Models;
using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading.Bitunix;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading.Bitunix
{
    /// <summary>
    /// Exercises PollOnceAsync directly against a fake IBitunixRestClientFuturesApi - the DB-backed StartAsync
    /// (real CopyGroup lookup, real BitunixRestClient construction) isn't exercised here, matching this
    /// codebase's convention of testing the engine-facing logic in isolation from real exchange/DB wiring
    /// (see SimulatorMasterEventSourceTests for the equivalent split on the Simulator side).
    /// </summary>
    public class BitunixMasterEventSourceTests
    {
        private static BitunixMasterEventSource CreateSource(TimeSpan? pollInterval = null)
            => new(new TestDbContextFactory(Guid.NewGuid().ToString()), NullLogger.Instance, groupId: 1, TradingMode.PerpetualLinear, pollInterval ?? TimeSpan.FromSeconds(5));

        [Test]
        public async Task PollOnceAsync_NewFilledOrder_RaisesFuturesOrdersUpdatedWithCorrectMapping()
        {
            var source = CreateSource();
            var api = new FakeBitunixFuturesApi();
            var fillTime = DateTime.UtcNow;
            api.TradingFake.OrderHistory.Add(new BitunixOrder
            {
                OrderId = "o1",
                ClientOrderId = "external-bot-order-1",
                Symbol = "BTCUSDT",
                Quantity = 1m,
                QuantityFilled = 1m,
                Status = OrderStatus.Filled,
                Side = OrderSide.Buy,
                ReduceOnly = false,
                OrderTypeInternal = OrderType.Market,
                CreateTime = fillTime,
                UpdateTime = fillTime
            });
            api.TradingFake.UserTrades.Add(new BitunixUserTrade { OrderId = "o1", Quantity = 1m, Price = 50000m });

            SharedFuturesOrder[]? published = null;
            source.FuturesOrdersUpdated += orders => { published = orders; return Task.CompletedTask; };

            var newLastPollTime = await source.PollOnceAsync(api, fillTime.AddMinutes(-1), CancellationToken.None);

            Assert.That(published, Is.Not.Null);
            var evt = published!.Single();
            Assert.That(evt.OrderId, Is.EqualTo("o1"));
            Assert.That(evt.ClientOrderId, Is.EqualTo("external-bot-order-1"));
            Assert.That(evt.Side, Is.EqualTo(SharedOrderSide.Buy));
            Assert.That(evt.ReduceOnly, Is.False);
            Assert.That(evt.AveragePrice, Is.EqualTo(50000m));
            Assert.That(evt.Status, Is.EqualTo(SharedOrderStatus.Filled));
            Assert.That(newLastPollTime, Is.EqualTo(fillTime));
        }

        [Test]
        public async Task PollOnceAsync_ReduceOnlyOrder_MapsAsCloseOrder()
        {
            var source = CreateSource();
            var api = new FakeBitunixFuturesApi();
            var fillTime = DateTime.UtcNow;
            api.TradingFake.OrderHistory.Add(new BitunixOrder { OrderId = "o2", Symbol = "BTCUSDT", QuantityFilled = 1m, Status = OrderStatus.Filled, Side = OrderSide.Sell, ReduceOnly = true, CreateTime = fillTime, UpdateTime = fillTime });
            api.TradingFake.UserTrades.Add(new BitunixUserTrade { OrderId = "o2", Quantity = 1m, Price = 51000m });

            SharedFuturesOrder[]? published = null;
            source.FuturesOrdersUpdated += orders => { published = orders; return Task.CompletedTask; };

            await source.PollOnceAsync(api, fillTime.AddMinutes(-1), CancellationToken.None);

            var evt = published!.Single();
            Assert.That(evt.ReduceOnly, Is.True);
            Assert.That(evt.IsCloseOrder, Is.True);
        }

        [Test]
        public async Task PollOnceAsync_NoNewOrders_DoesNotPublish_AndLastPollTimeUnchanged()
        {
            var source = CreateSource();
            var api = new FakeBitunixFuturesApi();

            var published = false;
            source.FuturesOrdersUpdated += _ => { published = true; return Task.CompletedTask; };

            var lastPollTime = DateTime.UtcNow.AddMinutes(-1);
            var result = await source.PollOnceAsync(api, lastPollTime, CancellationToken.None);

            Assert.That(published, Is.False);
            Assert.That(result, Is.EqualTo(lastPollTime));
        }

        [Test]
        public async Task PollOnceAsync_ApiCallFails_DoesNotThrow_LastPollTimeUnchanged_NeverPublishes()
        {
            var source = CreateSource();
            var api = new FakeBitunixFuturesApi();
            api.TradingFake.GetOrderHistorySucceeds = false;
            api.TradingFake.OrderHistory.Add(new BitunixOrder { OrderId = "o3", Symbol = "BTCUSDT", QuantityFilled = 1m, Status = OrderStatus.Filled, Side = OrderSide.Buy, CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow });

            var published = false;
            source.FuturesOrdersUpdated += _ => { published = true; return Task.CompletedTask; };

            var lastPollTime = DateTime.UtcNow;
            var result = await source.PollOnceAsync(api, lastPollTime, CancellationToken.None);

            Assert.That(published, Is.False);
            Assert.That(result, Is.EqualTo(lastPollTime));
        }
    }
}
