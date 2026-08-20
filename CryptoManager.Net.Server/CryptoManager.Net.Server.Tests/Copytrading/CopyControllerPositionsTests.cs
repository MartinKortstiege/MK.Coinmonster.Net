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

            public Fixture(TrackerContext dbContext, int userId, Dictionary<string, string?>? configOverrides = null)
            {
                DbContext = dbContext;
                ExchangeState = new FakeExchangeState();
                ReconciliationTrigger = new FakeReconciliationTrigger();
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(configOverrides ?? []).Build();
                var accountResolver = new AccountResolver(dbContext);
                var copyJournal = new CopyJournal(dbContext);
                var clientFactory = new FakeChildTradingClientFactory(ExchangeState);
                var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
                var executor = new CopyTradeExecutor(dbContext, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance, new PositionCloseNotifier(dbContext, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance));

                Controller = new CopyController(
                    NullLogger<CopyController>.Instance,
                    dbContext,
                    accountResolver,
                    copyJournal,
                    clientFactory,
                    new FakeCopyFeeHistoryClient(),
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
        public async Task GetPositionsAsync_ChildDoesNotHoldSymbolAndItIsNotTradableThere_MarksChildSymbolTradableFalseAndLogsOnce()
        {
            // Explicit ask: FILUSDT couldn't be manually copied because it wasn't (yet) listed for trading
            // on the Child exchange at all - the Copy button should be disabled proactively instead of only
            // failing opaquely after the click, and the reason should be visible in the Detail history.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            // No SymbolRules entry for FILUSDT at all - not listed on the Child exchange.
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("FIL", "USDT", 100m, 5m));

            var result = await fixture.Controller.GetPositionsAsync(groupId, childAccountId);
            Assert.That(result.Success, Is.True);
            var row = result.Data!.Single();
            Assert.That(row.Symbol, Is.EqualTo("FILUSDT"));
            Assert.That(row.ChildSymbolTradable, Is.False);

            var entriesAfterFirstLoad = await db.CopyJournalEntries.Where(x => x.CopyGroupId == groupId).CountAsync();
            Assert.That(entriesAfterFirstLoad, Is.EqualTo(1)); // one warning logged

            // Reloading the page again while the condition persists must not spam a second entry.
            await fixture.Controller.GetPositionsAsync(groupId, childAccountId);
            var entriesAfterSecondLoad = await db.CopyJournalEntries.Where(x => x.CopyGroupId == groupId).CountAsync();
            Assert.That(entriesAfterSecondLoad, Is.EqualTo(1));
        }

        [Test]
        public async Task GetPositionsAsync_ChildAlreadyHoldsSymbol_ChildSymbolTradableStaysTrueRegardlessOfListing()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            // No SymbolRules entry either, but the Child already holds the position - obviously tradable there.
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("FIL", "USDT", 100m, 5m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("FIL", "USDT", 100m, 5m));

            var result = await fixture.Controller.GetPositionsAsync(groupId, childAccountId);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Single().ChildSymbolTradable, Is.True);
        }

        [Test]
        public async Task ClosePositionAsync_BothSidesOpen_ClosesChildOnlyNeverMaster()
        {
            // The Master's own trades are opened/closed by an external bot the user runs independently -
            // this button must never place an order back on the Master (would fight the bot's own state for
            // a position this app has no business touching), only ever close the Child leg it actually opened.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, 50000m));

            var result = await fixture.Controller.ClosePositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            Assert.That(fixture.ExchangeState.Orders.Count(x => x.Side == SharedOrderSide.Sell), Is.EqualTo(1)); // Child-only reduce-only close
            Assert.That(fixture.ExchangeState.PositionsFor(masterAccountId).Single().PositionSize, Is.EqualTo(1m)); // Master left untouched
            Assert.That(fixture.ReconciliationTrigger.RequestCount, Is.EqualTo(1));
        }

        [Test]
        public async Task ClosePositionAsync_OnlyMasterOpen_ReturnsErrorAndNeverTouchesMaster()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));

            var result = await fixture.Controller.ClosePositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.False);
            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
            Assert.That(fixture.ExchangeState.PositionsFor(masterAccountId).Single().PositionSize, Is.EqualTo(1m));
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
        public async Task SetPositionTpSlAsync_TpAndSl_SetsChildOnlyAndAppliesSoftStop()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, 50000m));

            var result = await fixture.Controller.SetPositionTpSlAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long, tpPrice: 55000m, slPrice: 48000m);

            Assert.That(result.Success, Is.True);
            var childPosition = fixture.ExchangeState.PositionsFor(childAccountId).Single();
            Assert.That(childPosition.TakeProfitPrice, Is.EqualTo(55000m));
            Assert.That(childPosition.StopLossPrice, Is.EqualTo(48000m));
            // Master is never touched by a manual Child-only TP/SL set.
            Assert.That(fixture.ExchangeState.PositionsFor(masterAccountId).Single().TakeProfitPrice, Is.Null);

            var block = await db.CopyLinkSymbolBlocks.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT" && x.PositionSide == SharedPositionSide.Long);
            Assert.That(block.Mode, Is.EqualTo(CopySymbolStopMode.SoftStop));
        }

        [Test]
        public async Task SetPositionTpSlAsync_UpdatesOpenCopyTradeRow()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);
            db.CopyTrades.Add(new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = "M-1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 1m,
                ChildQty = 1m,
                ChildEntryPrice = 50000m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, 50000m));

            var result = await fixture.Controller.SetPositionTpSlAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long, tpPrice: 55000m, slPrice: null);

            Assert.That(result.Success, Is.True);
            var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId);
            Assert.That(trade.TpPrice, Is.EqualTo(55000m));
            Assert.That(trade.SlPrice, Is.Null); // untouched - only TP was provided
        }

        [Test]
        public async Task SetPositionTpSlAsync_NoValuesProvided_ReturnsError()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, _, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);
            var fixture = new Fixture(db, userId: 1);

            var result = await fixture.Controller.SetPositionTpSlAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long, tpPrice: null, slPrice: null);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task SetPositionTpSlAsync_ChildPositionNotFound_ReturnsError()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);
            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            // Child has no open BTCUSDT position.

            var result = await fixture.Controller.SetPositionTpSlAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long, tpPrice: 55000m, slPrice: null);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task SetPositionTpSlAsync_ExchangeRejectsTp_ReturnsErrorAndDoesNotApplySoftStop()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);
            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            fixture.ExchangeState.NextTpSlSetShouldFail = true;

            var result = await fixture.Controller.SetPositionTpSlAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long, tpPrice: 55000m, slPrice: null);

            Assert.That(result.Success, Is.False);
            var block = await db.CopyLinkSymbolBlocks.SingleOrDefaultAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(block, Is.Null); // a failed exchange call must not still soft-stop the symbol
        }

        [Test]
        public async Task SetPositionTpSlAsync_SpotGroup_ReturnsError()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = 1, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();
            var group = new CopyGroup { UserId = 1, Name = "SpotGroup", MasterAccountId = master.Id, MasterTradingMode = TradingMode.Spot, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();
            db.CopyLinks.Add(new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1m, Enabled = true });
            await db.SaveChangesAsync();

            var fixture = new Fixture(db, userId: 1);
            var result = await fixture.Controller.SetPositionTpSlAsync(group.Id, "BTCUSDT", child.Id, SharedPositionSide.Long, tpPrice: 55000m, slPrice: null);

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

        [Test]
        public async Task SyncPositionAsync_OrderAcceptedButNeverFills_ReturnsFailureCancelsOrderAndDoesNotMarkSynced()
        {
            // Regression: PlaceMarketOrderAsync passes the Master's AverageOpenPrice as a reference price -
            // needed by exchanges (confirmed: Bybit) that simulate a "Market" order via an aggressively-priced
            // Limit order using that reference price. For a position that's been open a while, that price is a
            // cost basis, not a current market price - if the market has since moved, the exchange can accept
            // the order but never actually fill it (a resting, forgotten Limit order), while the previous
            // implementation would still happily mark the sync as successful and write the desired quantity
            // into the DB. Reported live: NEARUSDT Short manual sync looked "Copied" in the DB but the
            // position never actually appeared on the Child account.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);
            var seededLink = await db.CopyLinks.SingleAsync(x => x.Id == linkId);
            seededLink.RequiresManualSync = true;
            await db.SaveChangesAsync();

            var fixture = new Fixture(db, userId: 1, configOverrides: new() { ["Copytrading:FillPollAttempts"] = "2", ["Copytrading:FillPollDelayMs"] = "1" });
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.AutoFill = false; // simulate an order that gets accepted but never fills
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            // Child starts fully flat.

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.False);
            var order = fixture.ExchangeState.Orders.Single();
            Assert.That(order.Status, Is.EqualTo(SharedOrderStatus.Canceled)); // stray order cleaned up, not left resting
            Assert.That(await db.CopyTrades.AnyAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT"), Is.False); // no bookkeeping for a fill that never happened
            var updatedLink = await db.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(updatedLink.RequiresManualSync, Is.True); // still flagged - sync did not actually succeed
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
            // Child-only (see ClosePositionAsync_BothSidesOpen_ClosesChildOnlyNeverMaster) - exactly one order.
            Assert.That(fixture.ExchangeState.Orders.Count(x => x.Side == SharedOrderSide.Buy), Is.EqualTo(1));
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
        public async Task SyncPositionAsync_ChildFlatInOneWayMode_SwitchesToHedgeBeforeOpening()
        {
            // Explicit ask: before a manual sync, proactively switch a still-OneWay Child to Hedge mode so
            // future independent Long/Short tracking on this symbol works without ever hitting the
            // netting/refusal cases below - only actually possible while the symbol is flat (Bybit rejects
            // the switch otherwise, see TrySetHedgeModeAsync's doc comment / FakeChildTradingClient's fake).
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            Assert.That(fixture.ExchangeState.PositionMode, Is.EqualTo(SharedPositionMode.OneWay)); // starting point
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            // Child starts fully flat - the only state Bybit actually allows a mode switch in.

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            Assert.That(fixture.ExchangeState.PositionMode, Is.EqualTo(SharedPositionMode.HedgeMode));
            var order = fixture.ExchangeState.Orders.Single();
            Assert.That(order.PositionSide, Is.EqualTo(SharedPositionSide.Long)); // placed as Hedge, not OneWay
        }

        [Test]
        public async Task SyncPositionAsync_ChildOneWayModeHoldsOppositeSideMasterHasBoth_RefusesInsteadOfNetting()
        {
            // Regression: Master running Hedge-style (independent Long+Short) on a symbol while the Child
            // is still in One-Way mode for that symbol - syncing one side used to "self-heal" by netting a
            // plain order against whatever sits in the Child's single OneWay slot, which is correct when
            // that's a genuine Child mistake but catastrophic when it's a legitimate, independent position:
            // reported live, syncing a Master NEAR Long replaced/closed an existing Child NEAR Short
            // instead of opening an independent Long alongside it.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionMode = SharedPositionMode.OneWay; // Child stuck in One-Way for this symbol
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, SharedPositionSide.Long));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, SharedPositionSide.Short));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, 50000m, SharedPositionSide.Short));

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.False);
            Assert.That(fixture.ExchangeState.Orders, Is.Empty); // existing Child Short left untouched, no netting order placed
        }

        [Test]
        public async Task SyncPositionAsync_UsesFreshTickerPriceNotStaleMasterEntryPrice()
        {
            // Regression: a manually-synced Master position can have been open for days/weeks -
            // AverageOpenPrice is its cost basis, not a current market price. Exchanges that need a
            // reference price to simulate a Market order (confirmed: Bybit) use it as a price-band anchor -
            // a stale cost basis there gets the order rejected outright (confirmed live: LINKUSDT "order
            // price higher than the maximum buying price") or silently accepted but never filled (confirmed
            // live: NEARUSDT). A fresh ticker price must be preferred when available.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.LastPrice = 55000m; // current market - far from the Master's stale entry price
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 40000m)); // stale cost basis

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            var order = fixture.ExchangeState.Orders.Single();
            Assert.That(order.AveragePrice, Is.EqualTo(55000m)); // used the fresh ticker price, not the stale 40000 entry price
        }

        [Test]
        public async Task GetPositionHistoryAsync_ReturnsTradeLinkedAndTradelessEntriesForThisPositionOnly_NewestFirst()
        {
            // Backs the positions dashboard's "Detail" history popup - must combine entries tied to a
            // CopyTrade for this exact (link, symbol, side) with trade-less entries (manual sync/close
            // errors etc., which fire before or without ever creating a CopyTrade row) matched via their
            // JSON payload's Symbol/LinkId instead - and must not leak entries for an unrelated symbol on
            // the same link.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);
            var fixture = new Fixture(db, userId: 1);

            var trade = new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = "m1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 1m,
                MasterEntryPrice = 50000m,
                ChildQty = 1m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            };
            db.CopyTrades.Add(trade);
            await db.SaveChangesAsync();

            var journal = new CopyJournal(db);
            await journal.LogAsync(1, groupId, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Copied, before: null, after: new { ChildQty = 1m }); // trade-linked, oldest
            await journal.LogAsync(1, groupId, null, CopyJournalLevel.Error, CopyJournalEventType.Error, before: null, after: new { Symbol = "BTCUSDT", LinkId = linkId, Message = "Order placement failed: boom" }); // trade-less, matches this position, newest
            await journal.LogAsync(1, groupId, null, CopyJournalLevel.Error, CopyJournalEventType.Error, before: null, after: new { Symbol = "ETHUSDT", LinkId = linkId, Message = "unrelated symbol on the same link" }); // must not appear

            var result = await fixture.Controller.GetPositionHistoryAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            var entries = result.Data!.ToList();
            Assert.That(entries, Has.Count.EqualTo(2));
            Assert.That(entries[0].EventType, Is.EqualTo(CopyJournalEventType.Error)); // newest first
            Assert.That(entries[0].MessageJson, Does.Contain("Order placement failed"));
            Assert.That(entries[1].EventType, Is.EqualTo(CopyJournalEventType.Copied));
        }

        [Test]
        public async Task SyncPositionAsync_OrderPlacementFails_ErrorMessageWrapsRawErrorCodeInBrackets()
        {
            // The UI detects a Bybit 30208/30209 price-band rejection specifically (to offer a "retry with
            // larger tolerance" prompt) by looking for the raw exchange error code embedded in the message
            // - this locks in that the code is always wrapped in brackets right after "Order placement
            // failed: ", regardless of what the code actually is.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            fixture.ExchangeState.NextPlaceShouldFail = true;

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.False);
            var message = result.Errors.First().Message!;
            Assert.That(message, Does.Contain("Simulated insufficient balance"));
            Assert.That(message, Does.Match(@"^Order placement failed: \[.*\]"));
        }

        [Test]
        public async Task SyncPositionAsync_WithCustomSlippageTolerance_PassesItThroughToTheOrder()
        {
            // Backs the "retry with larger price tolerance" dialog - a second manual sync attempt after a
            // price-band rejection must actually use the higher tolerance, not silently fall back to the
            // default 5%.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long, slippageTolerancePct: 10m);

            Assert.That(result.Success, Is.True);
            Assert.That(fixture.ExchangeState.Orders.Single().SlippageTolerancePct, Is.EqualTo(10m));
        }

        [Test]
        public async Task LogSyncRetryDeclinedAsync_WritesAJournalEntryVisibleInPositionHistory()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1);
            var fixture = new Fixture(db, userId: 1);

            var result = await fixture.Controller.LogSyncRetryDeclinedAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);
            Assert.That(result.Success, Is.True);

            var history = await fixture.Controller.GetPositionHistoryAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);
            Assert.That(history.Success, Is.True);
            var entry = history.Data!.Single();
            Assert.That(entry.MessageJson, Does.Contain("UserDeclinedTolerantRetry"));
        }

        [Test]
        public async Task SyncPositionAsync_DeltaExceedsMaxOrderQuantity_SplitsIntoMultipleOrdersSummingToTarget()
        {
            // Reported live: a manual sync needing 13,005 MASK (Master position * a 5x Factor) was rejected
            // outright by Bybit ("exceeds maximum limit allowed", error 10001) because a single Market order
            // on that symbol is capped well below that. Must split into several sequential orders that
            // together reach the full desired quantity, instead of failing the whole sync.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1, factor: 1.0m);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.MaxMarketOrderQuantity = 0.4m;
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            // Child starts fully flat - desired = 1.0, which needs ceil(1.0 / 0.4) = 3 orders.

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(3));
            Assert.That(fixture.ExchangeState.Orders.All(x => x.Quantity <= 0.4m), Is.True, "every chunk must respect the exchange's max order quantity");
            Assert.That(fixture.ExchangeState.Orders.Sum(x => x.Quantity), Is.EqualTo(1.0m), "the chunks must sum to exactly the desired total, not leave a rounding remainder unsynced");
        }

        [Test]
        public async Task SyncPositionAsync_MiddleChunkFails_RecordsOnlyTheActuallyFilledQtyAndStaysFlaggedOutOfSync()
        {
            // The DB must reflect the real exchange state, not the original intent: if a split sync's later
            // chunk fails after earlier ones already filled, the Child really did just grow by those earlier
            // chunks - bookkeeping the full original target here would silently claim a sync that only
            // partially happened, the same class of bug the fill-confirmation poll exists to prevent for a
            // single order.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1, factor: 1.0m);
            var seededLink = await db.CopyLinks.SingleAsync(x => x.Id == linkId);
            seededLink.RequiresManualSync = true;
            await db.SaveChangesAsync();

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.MaxMarketOrderQuantity = 0.4m;
            fixture.ExchangeState.FailPlaceOrderCallNumber = 2; // chunk 2 of 3 fails - chunk 1 (0.3333) already succeeded
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.False);
            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1), "only the one successful chunk should have been placed");
            var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.ChildQty, Is.EqualTo(fixture.ExchangeState.Orders.Single().Quantity), "ChildQty must reflect only what actually filled, not the full 1.0 target");
            Assert.That(trade.ChildQty, Is.LessThan(1.0m));

            var updatedLink = await db.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(updatedLink.RequiresManualSync, Is.True, "still out of sync - the full target wasn't reached");
        }

        // --- ChildEntryPrice bookkeeping (previously never updated when enlarging/reducing an already-
        // tracked position - confirmed live: SUSHIUSDT's Short average stayed NULL across two real syncs) ---

        [Test]
        public async Task SyncPositionAsync_ChildOpeningFromFlat_RecordsChildEntryPriceAsFillPrice()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1, factor: 1.0m);

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            fixture.ExchangeState.LastPrice = 49500m; // the order's reference/fill price - Child is flat, so this becomes its entry price directly

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.ChildEntryPrice, Is.EqualTo(49500m));
        }

        [Test]
        public async Task SyncPositionAsync_ChildEnlargingSameDirection_BlendsExistingAndFillPrice()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1, factor: 1.0m);
            db.CopyTrades.Add(new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = "m1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 1m,
                MasterEntryPrice = 50000m,
                ChildQty = 1m,
                ChildEntryPrice = 52000m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            // Master grows to 2.0 -> Child needs +1.0 more. Live position matches the seeded trade (1.0 @ 52000).
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 2m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1m, 52000m));
            fixture.ExchangeState.LastPrice = 48000m; // gap fills at this price -> blended = (1*52000 + 1*48000) / 2 = 50000

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.ChildQty, Is.EqualTo(2m));
            Assert.That(trade.ChildEntryPrice, Is.EqualTo(50000m));
        }

        [Test]
        public async Task SyncPositionAsync_ChildReducing_LeavesChildEntryPriceUnchanged()
        {
            // Reducing a position never changes the average entry price of what remains - only a growing
            // fill does. Backfills from the live snapshot here only because the seeded trade's own
            // ChildEntryPrice was never set (the exact pre-existing gap this fix addresses), not because the
            // reduction itself changed anything.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, userId: 1, factor: 1.0m);
            db.CopyTrades.Add(new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = "m1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 2m,
                MasterEntryPrice = 50000m,
                ChildQty = 2m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            var fixture = new Fixture(db, userId: 1);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            // Master shrinks to 1.0 -> Child must reduce from 2.0 to 1.0 (a reduce-only order).
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 2m, 52000m));
            fixture.ExchangeState.LastPrice = 40000m; // irrelevant to the resulting average for a pure reduction

            var result = await fixture.Controller.SyncPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.ChildQty, Is.EqualTo(1m));
            Assert.That(trade.ChildEntryPrice, Is.EqualTo(52000m)); // backfilled from the live pre-order snapshot, unchanged by the reduction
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
