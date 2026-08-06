using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading.Simulator;
using CryptoManager.Net.Server.Tests.TestUtilities;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading.Simulator
{
    public class SimulatorChildTradingClientTests
    {
        private static SimulatorChildTradingClient CreateClient(TestDbContextFactory dbContextFactory, int userApiKeyId = 1)
            => new(dbContextFactory, userApiKeyId, TradingMode.PerpetualLinear);

        [Test]
        public async Task PlaceMarketOrderAsync_NewEntry_CreatesOpenPositionAndReportsFilledOnPoll()
        {
            var dbContextFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var client = CreateClient(dbContextFactory);

            var result = await client.PlaceMarketOrderAsync("BTC", "USDT", SharedOrderSide.Buy, 1m, "client-1", referencePrice: 50000m, reduceOnly: false, positionSide: SharedPositionSide.Long, CancellationToken.None);

            Assert.That(result.Success, Is.True);

            var order = await client.GetOrderAsync("BTC", "USDT", result.Data!, CancellationToken.None);
            Assert.That(order, Is.Not.Null);
            Assert.That(order!.Status, Is.EqualTo(SharedOrderStatus.Filled));
            Assert.That(order.AveragePrice, Is.EqualTo(50000m));

            var positions = await client.GetPositionsAsync(CancellationToken.None);
            Assert.That(positions, Has.Count.EqualTo(1));
            Assert.That(positions[0].PositionSize, Is.EqualTo(1m));
            Assert.That(positions[0].AverageOpenPrice, Is.EqualTo(50000m));
        }

        [Test]
        public async Task PlaceMarketOrderAsync_AddToExistingPosition_UpdatesWeightedAveragePrice()
        {
            var dbContextFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var client = CreateClient(dbContextFactory);

            await client.PlaceMarketOrderAsync("BTC", "USDT", SharedOrderSide.Buy, 1m, "c1", 50000m, false, SharedPositionSide.Long, CancellationToken.None);
            await client.PlaceMarketOrderAsync("BTC", "USDT", SharedOrderSide.Buy, 1m, "c2", 60000m, false, SharedPositionSide.Long, CancellationToken.None);

            var positions = await client.GetPositionsAsync(CancellationToken.None);
            Assert.That(positions, Has.Count.EqualTo(1));
            Assert.That(positions[0].PositionSize, Is.EqualTo(2m));
            Assert.That(positions[0].AverageOpenPrice, Is.EqualTo(55000m)); // (1*50000 + 1*60000) / 2
        }

        [Test]
        public async Task PlaceMarketOrderAsync_ReduceOnlyPartialClose_DecrementsQtyAndKeepsAveragePrice()
        {
            var dbContextFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var client = CreateClient(dbContextFactory);

            await client.PlaceMarketOrderAsync("BTC", "USDT", SharedOrderSide.Buy, 2m, "c1", 50000m, false, SharedPositionSide.Long, CancellationToken.None);
            await client.PlaceMarketOrderAsync("BTC", "USDT", SharedOrderSide.Sell, 1m, "c2", 55000m, reduceOnly: true, SharedPositionSide.Long, CancellationToken.None);

            var positions = await client.GetPositionsAsync(CancellationToken.None);
            Assert.That(positions, Has.Count.EqualTo(1));
            Assert.That(positions[0].PositionSize, Is.EqualTo(1m));
            Assert.That(positions[0].AverageOpenPrice, Is.EqualTo(50000m), "a partial close must not change the cost basis of what's still open");
        }

        [Test]
        public async Task PlaceMarketOrderAsync_ReduceOnlyFullClose_PositionExcludedFromGetPositionsAsync()
        {
            var dbContextFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var client = CreateClient(dbContextFactory);

            await client.PlaceMarketOrderAsync("BTC", "USDT", SharedOrderSide.Buy, 1m, "c1", 50000m, false, SharedPositionSide.Long, CancellationToken.None);
            await client.PlaceMarketOrderAsync("BTC", "USDT", SharedOrderSide.Sell, 1m, "c2", 55000m, reduceOnly: true, SharedPositionSide.Long, CancellationToken.None);

            var positions = await client.GetPositionsAsync(CancellationToken.None);
            Assert.That(positions, Is.Empty, "a fully-closed (Qty=0) position must not show up as open, same convention SdkChildTradingClient/MasterTracking use");
        }

        [Test]
        public async Task GetAllSymbolRulesAsync_SymbolFromAnyImportedPlan_ReturnsPermissiveRule()
        {
            var dbContextFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            using (var db = dbContextFactory.CreateDbContext())
            {
                var apiKey = new Database.Models.UserApiKey { UserId = 1, Name = "M", Exchange = "Simulator", Key = "n/a", Secret = "n/a" };
                db.UserApiKeys.Add(apiKey);
                await db.SaveChangesAsync();

                db.SimulatorPlans.Add(new Database.Models.SimulatorPlan
                {
                    UserApiKeyId = apiKey.Id,
                    Name = "p",
                    SourceFileName = "p.csv",
                    ImportedAt = DateTime.UtcNow,
                    Entries = new List<Database.Models.SimulatorPlanEntry>
                    {
                        new() { SequenceNumber = 1, Timestamp = DateTime.UtcNow, EventType = Database.Models.SimulatorPlanEventType.Entry, Symbol = "ETHUSDT", BaseAsset = "ETH", QuoteAsset = "USDT", PositionSide = SharedPositionSide.Long, Qty = 1m, Price = 3000m, ExchangeOrderId = "o1" }
                    }
                });
                await db.SaveChangesAsync();
            }

            var client = CreateClient(dbContextFactory);
            var rules = await client.GetAllSymbolRulesAsync(CancellationToken.None);

            Assert.That(rules.Any(x => x.BaseAsset == "ETH" && x.QuoteAsset == "USDT" && x.Trading), Is.True,
                "a symbol from an imported plan must resolve to a tradable rule, or VolumeCalculator.CalculateAsync would hard-reject every simulated order for it");
        }

        [Test]
        public async Task GetAccountBalanceSummaryAsync_NoRowYet_LazilyCreatesDefaultBalance()
        {
            var dbContextFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var client = CreateClient(dbContextFactory);

            var summary = await client.GetAccountBalanceSummaryAsync(CancellationToken.None);

            Assert.That(summary, Is.Not.Null);
            Assert.That(summary!.Equity, Is.GreaterThan(0m));

            // Second call must return the SAME persisted balance, not create a new one with fresh defaults.
            var again = await client.GetAccountBalanceSummaryAsync(CancellationToken.None);
            Assert.That(again!.Equity, Is.EqualTo(summary.Equity));
        }

        [Test]
        public async Task SetPositionTpSlAsync_ThenCancel_RoundTripsOnTheSamePosition()
        {
            var dbContextFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var client = CreateClient(dbContextFactory);
            await client.PlaceMarketOrderAsync("BTC", "USDT", SharedOrderSide.Buy, 1m, "c1", 50000m, false, SharedPositionSide.Long, CancellationToken.None);

            var setResult = await client.SetPositionTpSlAsync("BTC", "USDT", isTakeProfit: true, 60000m, SharedPositionMode.OneWay, SharedPositionSide.Long, CancellationToken.None);
            Assert.That(setResult.Success, Is.True);

            var positions = await client.GetPositionsAsync(CancellationToken.None);
            Assert.That(positions[0].TakeProfitPrice, Is.EqualTo(60000m));

            var cancelled = await client.CancelPositionTpSlAsync("BTC", "USDT", isTakeProfit: true, SharedPositionMode.OneWay, SharedPositionSide.Long, CancellationToken.None);
            Assert.That(cancelled, Is.True);

            positions = await client.GetPositionsAsync(CancellationToken.None);
            Assert.That(positions[0].TakeProfitPrice, Is.Null);
        }
    }
}
