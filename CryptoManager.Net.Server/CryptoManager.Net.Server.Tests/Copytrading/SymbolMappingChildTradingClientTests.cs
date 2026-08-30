using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Server.Tests.TestUtilities;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    /// <summary>
    /// Direct unit tests for the SymbolMappingChildTradingClient decorator - wraps a FakeChildTradingClient as
    /// `inner` so translation behavior can be asserted precisely, independent of any real exchange call.
    /// See CopySymbolMapping's own doc comment and the "Symbol-Mapping für abweichende Coin-Namen" plan for
    /// the full design rationale (per-user, per-exchange, translated transparently at the IChildTradingClient
    /// boundary so no existing Copytrading business logic needs to change).
    /// </summary>
    public class SymbolMappingChildTradingClientTests
    {
        private const int UserId = 1;
        private const string ChildExchange = "Bybit";
        private const int ChildAccountId = 42;

        private static async Task<TestDbContextFactory> SeedMappingAsync(params (string MasterBase, string MasterQuote, string ChildBase, string ChildQuote)[] mappings)
        {
            var factory = new TestDbContextFactory(Guid.NewGuid().ToString());
            using var db = factory.CreateDbContext();
            db.Users.Add(new User { Id = UserId, Email = "test@test.com" });
            foreach (var (masterBase, masterQuote, childBase, childQuote) in mappings)
            {
                db.CopySymbolMappings.Add(new CopySymbolMapping
                {
                    UserId = UserId,
                    ChildExchange = ChildExchange,
                    MasterBaseAsset = masterBase,
                    MasterQuoteAsset = masterQuote,
                    ChildBaseAsset = childBase,
                    ChildQuoteAsset = childQuote,
                    CreatedAt = DateTime.UtcNow
                });
            }
            await db.SaveChangesAsync();
            return factory;
        }

        private static SymbolMappingChildTradingClient CreateDecorator(FakeExchangeState state, TestDbContextFactory dbFactory)
            => new(new FakeChildTradingClient(state, ChildAccountId), dbFactory, UserId, ChildExchange, TradingMode.PerpetualLinear);

        [Test]
        public async Task PlaceMarketOrderAsync_MappedCoin_UsesChildAssetNames()
        {
            var dbFactory = await SeedMappingAsync(("1000BONK", "USDT", "BONK", "USDT"));
            var state = new FakeExchangeState();
            var client = CreateDecorator(state, dbFactory);

            await client.PlaceMarketOrderAsync("1000BONK", "USDT", SharedOrderSide.Buy, 100m, "order-1", null, false, null, CancellationToken.None);

            var order = state.Orders.Single();
            Assert.That(order.BaseAsset, Is.EqualTo("BONK"));
            Assert.That(order.QuoteAsset, Is.EqualTo("USDT"));
        }

        [Test]
        public async Task PlaceMarketOrderAsync_NoMappingForThisCoin_PassesThroughUnchanged()
        {
            var dbFactory = await SeedMappingAsync(); // no rows at all - the overwhelming common case
            var state = new FakeExchangeState();
            var client = CreateDecorator(state, dbFactory);

            await client.PlaceMarketOrderAsync("BTC", "USDT", SharedOrderSide.Buy, 1m, "order-1", null, false, null, CancellationToken.None);

            var order = state.Orders.Single();
            Assert.That(order.BaseAsset, Is.EqualTo("BTC"));
            Assert.That(order.QuoteAsset, Is.EqualTo("USDT"));
        }

        [Test]
        public async Task GetAllSymbolRulesAsync_MappedCoin_ReturnsRuleUnderMasterName()
        {
            var dbFactory = await SeedMappingAsync(("1000BONK", "USDT", "BONK", "USDT"));
            var state = new FakeExchangeState();
            state.Rules.Add(new SymbolRules("BONK", "USDT", true, null, null, null, null));
            state.Rules.Add(new SymbolRules("ETH", "USDT", true, null, null, null, null)); // unmapped - must stay unchanged
            var client = CreateDecorator(state, dbFactory);

            var rules = await client.GetAllSymbolRulesAsync(CancellationToken.None);

            var mapped = rules.Single(x => x.BaseAsset == "1000BONK");
            Assert.That(mapped.QuoteAsset, Is.EqualTo("USDT"));
            Assert.That(mapped.Trading, Is.True);
            Assert.That(rules.Any(x => x.BaseAsset == "ETH"), Is.True, "an unmapped rule must pass through unchanged");
        }

        [Test]
        public async Task GetPositionsAsync_MappedCoinWithSharedSymbol_RewritesSymbolAndSharedSymbolToMasterName()
        {
            var dbFactory = await SeedMappingAsync(("1000BONK", "USDT", "BONK", "USDT"));
            var state = new FakeExchangeState();
            state.PositionsFor(ChildAccountId).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BONK", "USDT"), "BONKUSDT", 100m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long });
            var client = CreateDecorator(state, dbFactory);

            var positions = await client.GetPositionsAsync(CancellationToken.None);

            var position = positions.Single();
            Assert.That(position.Symbol, Is.EqualTo("1000BONKUSDT"));
            Assert.That(position.SharedSymbol!.BaseAsset, Is.EqualTo("1000BONK"));
            Assert.That(position.SharedSymbol.QuoteAsset, Is.EqualTo("USDT"));
            Assert.That(position.PositionSize, Is.EqualTo(100m), "every other field must be preserved by the record `with` rewrite");
        }

        [Test]
        public async Task GetPositionsAsync_SharedSymbolNull_StillMatchesViaRawSymbolString()
        {
            // Regression for the confirmed real gap: SharedSymbol is not reliably populated on GetPositionsAsync
            // results (left null by design for Bybit's native position path) - reverse translation must not
            // depend on it.
            var dbFactory = await SeedMappingAsync(("1000BONK", "USDT", "BONK", "USDT"));
            var state = new FakeExchangeState();
            state.PositionsFor(ChildAccountId).Add(new SharedPosition(null, "BONKUSDT", 50m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Short, StopLossPrice = 1.23m });
            var client = CreateDecorator(state, dbFactory);

            var positions = await client.GetPositionsAsync(CancellationToken.None);

            var position = positions.Single();
            Assert.That(position.Symbol, Is.EqualTo("1000BONKUSDT"));
            Assert.That(position.SharedSymbol!.BaseAsset, Is.EqualTo("1000BONK"));
            Assert.That(position.StopLossPrice, Is.EqualTo(1.23m), "unrelated fields must survive even when SharedSymbol had to be freshly constructed");
        }

        [Test]
        public async Task GetPositionsAsync_UnmappedPosition_PassesThroughUnchanged()
        {
            var dbFactory = await SeedMappingAsync(("1000BONK", "USDT", "BONK", "USDT"));
            var state = new FakeExchangeState();
            state.PositionsFor(ChildAccountId).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "ETH", "USDT"), "ETHUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long });
            var client = CreateDecorator(state, dbFactory);

            var positions = await client.GetPositionsAsync(CancellationToken.None);

            var position = positions.Single();
            Assert.That(position.Symbol, Is.EqualTo("ETHUSDT"));
            Assert.That(position.SharedSymbol!.BaseAsset, Is.EqualTo("ETH"));
        }
    }
}
