using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    /// <summary>
    /// Controller-level coverage for CopyController's two new symbol-mapping endpoints
    /// (GetChildSymbolCandidatesAsync/SetSymbolMappingAsync), wired through the REAL
    /// MappingAwareChildTradingClientFactory (wrapping a FakeChildTradingClientFactory as `inner`, not
    /// CopyControllerPositionsTests.cs's own plain FakeChildTradingClientFactory) so these tests exercise the
    /// actual production decorator wiring end-to-end, not just the fake's pass-through behavior. See
    /// SymbolMappingChildTradingClientTests.cs for the decorator's own unit-level coverage.
    /// </summary>
    public class SymbolMappingEndpointsTests
    {
        private sealed class Fixture
        {
            public CopyController Controller { get; }
            public TrackerContext DbContext { get; }
            public FakeExchangeState ExchangeState { get; }

            public Fixture(TestDbContextFactory dbContextFactory, int userId)
            {
                DbContext = dbContextFactory.CreateDbContext();
                ExchangeState = new FakeExchangeState();
                var configuration = new ConfigurationBuilder().Build();
                var accountResolver = new AccountResolver(DbContext);
                var copyJournal = new CopyJournal(DbContext);
                var rawClientFactory = new FakeChildTradingClientFactory(ExchangeState);
                var clientFactory = new MappingAwareChildTradingClientFactory(rawClientFactory, dbContextFactory);
                var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
                var executor = new CopyTradeExecutor(DbContext, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance, new PositionCloseNotifier(DbContext, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance));

                Controller = new CopyController(
                    NullLogger<CopyController>.Instance,
                    DbContext,
                    accountResolver,
                    copyJournal,
                    clientFactory,
                    new FakeCopyFeeHistoryClient(),
                    volumeCalculator,
                    new FakeReconciliationTrigger(),
                    executor)
                {
                    ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
                };
                Controller.ControllerContext.HttpContext.Items["userId"] = userId;
            }
        }

        private static async Task<(int GroupId, int LinkId, int ChildAccountId)> SeedGroupWithLinkAsync(TrackerContext db, int userId, string childExchange = "Bybit")
        {
            if (!await db.Users.AnyAsync(x => x.Id == userId))
            {
                db.Users.Add(new User { Id = userId, Email = $"user{userId}@test.com" });
                await db.SaveChangesAsync();
            }

            var master = new UserApiKey { UserId = userId, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = userId, Name = "Child", Exchange = childExchange, Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = userId, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1m, Enabled = true };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, child.Id);
        }

        [Test]
        public async Task GetChildSymbolCandidatesAsync_ReturnsRealChildListing_UnaffectedByOwnExistingMapping()
        {
            // Regression: the candidates endpoint must use the RAW client, not a mapping-aware one - a
            // mapping-aware client would rewrite the very entry the user is trying to re-map back to the
            // Master's own name, hiding it from the search results.
            var dbFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            using var seedDb = dbFactory.CreateDbContext();
            var (groupId, _, childAccountId) = await SeedGroupWithLinkAsync(seedDb, userId: 1);
            seedDb.CopySymbolMappings.Add(new CopySymbolMapping { UserId = 1, ChildExchange = "Bybit", MasterBaseAsset = "1000BONK", MasterQuoteAsset = "USDT", ChildBaseAsset = "BONK", ChildQuoteAsset = "USDT", CreatedAt = DateTime.UtcNow });
            await seedDb.SaveChangesAsync();

            var fixture = new Fixture(dbFactory, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BONK", "USDT", true, null, null, null, null));
            fixture.ExchangeState.Rules.Add(new SymbolRules("ETH", "USDT", true, null, null, null, null));
            fixture.ExchangeState.Rules.Add(new SymbolRules("DELISTED", "USDT", false, null, null, null, null));

            var result = await fixture.Controller.GetChildSymbolCandidatesAsync(groupId, "1000BONKUSDT", childAccountId);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Candidates.Select(x => x.BaseAsset), Does.Contain("BONK"), "the Child's real name must still show up, not get rewritten to the Master's own name");
            Assert.That(result.Data.Candidates.Select(x => x.BaseAsset), Does.Contain("ETH"));
            Assert.That(result.Data.Candidates.Select(x => x.BaseAsset), Does.Not.Contain("DELISTED"), "non-tradable rules must be filtered out");
        }

        [Test]
        public async Task GetChildSymbolCandidatesAsync_AnotherUserAlreadyMapped_SurfacesTheirChoiceAsASuggestion()
        {
            var dbFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            using var seedDb = dbFactory.CreateDbContext();
            var (groupId, _, childAccountId) = await SeedGroupWithLinkAsync(seedDb, userId: 2); // the querying user
            seedDb.Users.Add(new User { Id = 1, Email = "other@test.com" });
            seedDb.CopySymbolMappings.Add(new CopySymbolMapping { UserId = 1, ChildExchange = "Bybit", MasterBaseAsset = "1000BONK", MasterQuoteAsset = "USDT", ChildBaseAsset = "BONK", ChildQuoteAsset = "USDT", CreatedAt = DateTime.UtcNow });
            await seedDb.SaveChangesAsync();

            var fixture = new Fixture(dbFactory, userId: 2);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BONK", "USDT", true, null, null, null, null));

            var result = await fixture.Controller.GetChildSymbolCandidatesAsync(groupId, "1000BONKUSDT", childAccountId);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.SuggestedBaseAsset, Is.EqualTo("BONK"));
            Assert.That(result.Data.SuggestedQuoteAsset, Is.EqualTo("USDT"));

            // The suggestion must be display-only - user 2's own mapping table must still be empty.
            var ownMappings = await seedDb.CopySymbolMappings.Where(x => x.UserId == 2).CountAsync();
            Assert.That(ownMappings, Is.EqualTo(0));
        }

        [Test]
        public async Task SetSymbolMappingAsync_SavesMapping_AndNextGetPositionsCallMarksChildSymbolTradableTrue()
        {
            var dbFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            using var seedDb = dbFactory.CreateDbContext();
            var (groupId, _, childAccountId) = await SeedGroupWithLinkAsync(seedDb, userId: 1);

            var fixture = new Fixture(dbFactory, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BONK", "USDT", true, null, null, null, null));
            var masterAccountId = (await fixture.DbContext.CopyGroups.SingleAsync(x => x.Id == groupId)).MasterAccountId;
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "1000BONK", "USDT"), "1000BONKUSDT", 100m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 0.001m });

            var before = await fixture.Controller.GetPositionsAsync(groupId, childAccountId);
            Assert.That(before.Data!.Single().ChildSymbolTradable, Is.False, "sanity check: not tradable before any mapping exists");

            var saveResult = await fixture.Controller.SetSymbolMappingAsync(groupId, "1000BONKUSDT", childAccountId, "BONK", "USDT");
            Assert.That(saveResult.Success, Is.True);

            var after = await fixture.Controller.GetPositionsAsync(groupId, childAccountId);
            Assert.That(after.Data!.Single().ChildSymbolTradable, Is.True);

            var journalEntry = await fixture.DbContext.CopyJournalEntries.SingleAsync(x => x.CopyGroupId == groupId && x.EventType == CopyJournalEventType.SymbolMappingSet);
            Assert.That(journalEntry.Level, Is.EqualTo(CopyJournalLevel.Info));
        }

        [Test]
        public async Task SetSymbolMappingAsync_CalledTwice_UpdatesExistingRowInstead_OfCreatingASecondOne()
        {
            var dbFactory = new TestDbContextFactory(Guid.NewGuid().ToString());
            using var seedDb = dbFactory.CreateDbContext();
            var (groupId, _, childAccountId) = await SeedGroupWithLinkAsync(seedDb, userId: 1);
            var fixture = new Fixture(dbFactory, userId: 1);

            await fixture.Controller.SetSymbolMappingAsync(groupId, "1000BONKUSDT", childAccountId, "BONK", "USDT");
            await fixture.Controller.SetSymbolMappingAsync(groupId, "1000BONKUSDT", childAccountId, "BONK1000", "USDT"); // user corrects their mistake

            var mappings = await fixture.DbContext.CopySymbolMappings.Where(x => x.UserId == 1 && x.MasterBaseAsset == "1000BONK").ToListAsync();
            Assert.That(mappings, Has.Count.EqualTo(1));
            Assert.That(mappings.Single().ChildBaseAsset, Is.EqualTo("BONK1000"));
        }
    }
}
