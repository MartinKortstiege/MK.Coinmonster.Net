using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Server.Tests.TestUtilities;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    /// <summary>
    /// Covers the critical role-safety finding from the Symbol-Mapping design: IChildTradingClientFactory.
    /// Create is called for BOTH Master and Child roles through the identical method - applySymbolMapping
    /// defaulting to false, and this factory only wrapping when explicitly told to, is what keeps a Master's
    /// own native calls untouched even when this user happens to have unrelated mappings for the same
    /// exchange. See MappingAwareChildTradingClientFactory's own doc comment.
    /// </summary>
    public class MappingAwareChildTradingClientFactoryTests
    {
        [Test]
        public void Create_ApplySymbolMappingFalse_ReturnsTheInnerClientUnwrapped()
        {
            var state = new FakeExchangeState();
            var rawFactory = new FakeChildTradingClientFactory(state);
            var dbFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var factory = new MappingAwareChildTradingClientFactory(rawFactory, dbFactory);
            var account = new UserApiKey { UserId = 1, Exchange = "Bybit", Name = "Master", Key = "k", Secret = "s" };

            var client = factory.Create(account, TradingMode.PerpetualLinear); // default applySymbolMapping: false

            Assert.That(client, Is.Not.InstanceOf<SymbolMappingChildTradingClient>(), "a Master-role (or any non-opted-in) resolution must never be wrapped");
        }

        [Test]
        public async Task Create_ApplySymbolMappingTrue_ActuallyTranslatesEvenThoughInnerFactoryKnowsNothingOfMappings()
        {
            var state = new FakeExchangeState();
            state.Rules.Add(new SymbolRules("BONK", "USDT", true, null, null, null, null));
            var rawFactory = new FakeChildTradingClientFactory(state);
            var dbFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            using (var db = dbFactory.CreateDbContext())
            {
                db.Users.Add(new User { Id = 1, Email = "test@test.com" });
                db.CopySymbolMappings.Add(new CopySymbolMapping { UserId = 1, ChildExchange = "Bybit", MasterBaseAsset = "1000BONK", MasterQuoteAsset = "USDT", ChildBaseAsset = "BONK", ChildQuoteAsset = "USDT", CreatedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }
            var factory = new MappingAwareChildTradingClientFactory(rawFactory, dbFactory);
            var account = new UserApiKey { Id = 7, UserId = 1, Exchange = "Bybit", Name = "Child", Key = "k", Secret = "s" };

            var client = factory.Create(account, TradingMode.PerpetualLinear, applySymbolMapping: true);
            var rules = await client.GetAllSymbolRulesAsync(CancellationToken.None);

            Assert.That(rules.Single().BaseAsset, Is.EqualTo("1000BONK"));
        }
    }
}
