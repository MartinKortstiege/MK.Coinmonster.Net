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
    public class CopyControllerPositionsTests
    {
        private sealed class Fixture
        {
            public CopyController Controller { get; }
            public TrackerContext DbContext { get; }
            public FakeExchangeState ExchangeState { get; }
            public FakeReconciliationTrigger ReconciliationTrigger { get; }

            public Fixture(TrackerContext dbContext, int userId)
            {
                DbContext = dbContext;
                ExchangeState = new FakeExchangeState();
                ReconciliationTrigger = new FakeReconciliationTrigger();
                var configuration = new ConfigurationBuilder().Build();
                var accountResolver = new AccountResolver(dbContext);
                var copyJournal = new CopyJournal(dbContext);
                var clientFactory = new FakeChildTradingClientFactory(ExchangeState);
                var volumeCalculator = new VolumeCalculator(configuration);
                var executor = new CopyTradeExecutor(dbContext, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance);

                Controller = new CopyController(
                    NullLogger<CopyController>.Instance,
                    dbContext,
                    accountResolver,
                    copyJournal,
                    clientFactory,
                    volumeCalculator,
                    ReconciliationTrigger,
                    executor)
                {
                    ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
                };
                Controller.ControllerContext.HttpContext.Items["userId"] = userId;
            }
        }

        private static SharedPosition Position(string baseAsset, string quoteAsset, decimal size, decimal? entryPrice = null, SharedPositionSide side = SharedPositionSide.Long)
            => new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset), $"{baseAsset}{quoteAsset}", size, DateTime.UtcNow) { PositionSide = side, AverageOpenPrice = entryPrice };

        private static async Task<(int GroupId, int LinkId, int MasterAccountId, int ChildAccountId)> SeedGroupWithLinkAsync(TrackerContext db, int userId, decimal factor = 1.0m)
        {
            var master = new UserApiKey { UserId = userId, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = userId, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = userId, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = factor, Enabled = true };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, master.Id, child.Id);
        }

        [Test]
        public async Task GetSyncStatusAsync_ReturnsOnlyFlaggedLinks()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _, _) = await SeedGroupWithLinkAsync(db, userId: 1);
            var link = await db.CopyLinks.SingleAsync(x => x.Id == linkId);
            link.RequiresManualSync = true;
            await db.SaveChangesAsync();

            var fixture = new Fixture(db, userId: 1);
            var result = await fixture.Controller.GetSyncStatusAsync();

            Assert.That(result.Success, Is.True);
            var item = result.Data!.Single();
            Assert.That(item.GroupId, Is.EqualTo(groupId));
            Assert.That(item.LinkId, Is.EqualTo(linkId));
        }

        [Test]
        public async Task GetPositionsAsync_PairsMasterAndChildBySymbol_ComputesIsInSync()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 0.5m, 50100m)); // diverges >2%

            var result = await fixture.Controller.GetPositionsAsync(groupId, childAccountId);

            Assert.That(result.Success, Is.True);
            var row = result.Data!.Single();
            Assert.That(row.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(row.MasterQty, Is.EqualTo(1m));
            Assert.That(row.ChildQty, Is.EqualTo(0.5m));
            Assert.That(row.IsInSync, Is.False);
        }

        [Test]
        public async Task ClosePositionAsync_BothSidesOpen_ClosesBothIndependently()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, 50000m));

            var result = await fixture.Controller.ClosePositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            Assert.That(fixture.ExchangeState.Orders.Count(x => x.Side == SharedOrderSide.Sell), Is.EqualTo(2)); // one reduce-only close per side
            Assert.That(fixture.ReconciliationTrigger.RequestCount, Is.EqualTo(1));
        }

        [Test]
        public async Task ClosePositionAsync_NeitherSideOpen_ReturnsError()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, _, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);
            var fixture = new Fixture(db, userId: 1);

            var result = await fixture.Controller.ClosePositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task SyncPositionAsync_ChildBelowDesired_PlacesBuyAndClearsFlag()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);
            var seededLink = await db.CopyLinks.SingleAsync(x => x.Id == linkId);
            seededLink.RequiresManualSync = true;
            await db.SaveChangesAsync();

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 0.5m, 50000m));

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            var order = fixture.ExchangeState.Orders.Single();
            Assert.That(order.Side, Is.EqualTo(SharedOrderSide.Buy));
            Assert.That(order.Quantity, Is.EqualTo(0.5m));

            var updatedLink = await db.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(updatedLink.RequiresManualSync, Is.False);
        }

        [Test]
        public async Task SyncPositionAsync_NoExistingCopyTrade_CreatesOneSoFutureExitsAreTracked()
        {
            // Without this, a manually-synced position stays invisible to TP/SL reconciliation and the
            // event-driven exit path (both key off CopyTrade rows) - a later Master close would never
            // correctly close this Child position again.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            // Child starts fully flat - no CopyTrade exists yet either (e.g. a bootstrapped-but-not-yet-synced position).

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Copied));
        }

        // --- Short-side support (regression: opening a Short on the Master used to be invisible here
        // entirely - every position lookup filtered PositionSide == Long only) ---

        [Test]
        public async Task GetPositionsAsync_MasterShortChildLong_BothIndependentSideRowsShowOutOfSync()
        {
            // Master and Child both run Hedge mode (confirmed live) - a Master Short and a Child Long for
            // the same symbol are two independent (symbol, side) slots, not "the wrong side of one slot" -
            // each gets its own row, and each row is individually out of sync (one side has no counterpart
            // at all on the other account).
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, SharedPositionSide.Short));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, 50000m, SharedPositionSide.Long));

            var result = await fixture.Controller.GetPositionsAsync(groupId, childAccountId);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Count(), Is.EqualTo(2));

            var shortRow = result.Data!.Single(x => x.PositionSide == SharedPositionSide.Short);
            Assert.That(shortRow.MasterSide, Is.EqualTo("Short"));
            Assert.That(shortRow.ChildSide, Is.EqualTo(string.Empty));
            Assert.That(shortRow.IsInSync, Is.False);

            var longRow = result.Data!.Single(x => x.PositionSide == SharedPositionSide.Long);
            Assert.That(longRow.MasterSide, Is.EqualTo(string.Empty));
            Assert.That(longRow.ChildSide, Is.EqualTo("Long"));
            Assert.That(longRow.IsInSync, Is.False);
        }

        [Test]
        public async Task ClosePositionAsync_ShortPositionsBothSides_ClosesViaBuyNotSell()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, SharedPositionSide.Short));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, 50000m, SharedPositionSide.Short));

            var result = await fixture.Controller.ClosePositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Short);

            Assert.That(result.Success, Is.True);
            // Closing a Short must be a reduce-only Buy (covers it) - a Sell would enlarge the Short instead.
            Assert.That(fixture.ExchangeState.Orders.Count(x => x.Side == SharedOrderSide.Buy), Is.EqualTo(2));
        }

        [Test]
        public async Task SyncPositionAsync_MasterShortChildFlat_OpensShortNotLong()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, SharedPositionSide.Short));
            // Child starts fully flat.

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Short);

            Assert.That(result.Success, Is.True);
            var order = fixture.ExchangeState.Orders.Single();
            Assert.That(order.Side, Is.EqualTo(SharedOrderSide.Sell));
            Assert.That(order.Quantity, Is.EqualTo(1m));

            var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.Side, Is.EqualTo(SharedOrderSide.Sell));
        }

        [Test]
        public async Task SyncPositionAsync_ChildWronglyLongWhileMasterShort_FlipsToShortInOneOrder()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, SharedPositionSide.Short));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, 50000m, SharedPositionSide.Long));

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Short);

            Assert.That(result.Success, Is.True);
            var order = fixture.ExchangeState.Orders.Single();
            Assert.That(order.Side, Is.EqualTo(SharedOrderSide.Sell));
            Assert.That(order.Quantity, Is.EqualTo(2m)); // closes the wrong Long (1) and opens the correct Short (1)
        }

        [Test]
        public async Task SyncPositionAsync_AlreadyInSync_ReturnsErrorWithoutPlacingOrder()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, 50000m));

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.False);
            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
        }
    }
}
