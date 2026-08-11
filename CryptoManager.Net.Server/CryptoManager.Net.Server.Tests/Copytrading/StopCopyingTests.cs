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
    /// Covers "Bot beenden" (Phase 4): the link-wide CopyLink.CopyingStopped manual toggle (already
    /// introduced in Phase 2 for EquityGuardService, now also settable directly via UpdateLinkAsync) and the
    /// new per-position CopyLinkSymbolBlock table + stop-copying/resume-copying endpoints.
    /// </summary>
    public class StopCopyingTests
    {
        private sealed class ExecutorFixture
        {
            public CopyTradeExecutor Executor { get; }
            public TrackerContext DbContext { get; }
            public FakeExchangeState ExchangeState { get; }

            public ExecutorFixture(TrackerContext dbContext)
            {
                DbContext = dbContext;
                ExchangeState = new FakeExchangeState();
                ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, null, null, null, null));
                var configuration = new ConfigurationBuilder().Build();
                var accountResolver = new AccountResolver(dbContext);
                var copyJournal = new CopyJournal(dbContext);
                var clientFactory = new FakeChildTradingClientFactory(ExchangeState);
                var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
                Executor = new CopyTradeExecutor(dbContext, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance, new PositionCloseNotifier(dbContext, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance));
            }
        }

        private sealed class ControllerFixture
        {
            public CopyController Controller { get; }
            public TrackerContext DbContext { get; }
            public FakeExchangeState ExchangeState { get; }

            public ControllerFixture(TrackerContext dbContext, int userId)
            {
                DbContext = dbContext;
                ExchangeState = new FakeExchangeState();
                var configuration = new ConfigurationBuilder().Build();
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
                    new FakeReconciliationTrigger(),
                    executor)
                {
                    ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
                };
                Controller.ControllerContext.HttpContext.Items["userId"] = userId;
            }
        }

        private static async Task<(int GroupId, int LinkId, int ChildAccountId)> SeedGroupWithLinkAsync(TrackerContext db, int userId = 1, bool copyingStopped = false)
        {
            var master = new UserApiKey { UserId = userId, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = userId, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = userId, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1.0m, Enabled = true, CopyingStopped = copyingStopped };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, child.Id);
        }

        private static MasterEvent EntryEvent(int groupId, decimal qty, decimal price, SharedPositionSide side, string orderId = "master-order-1")
            => new MasterEvent { GroupId = groupId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.EntryFilled, Qty = qty, Price = price, ExchangeOrderId = orderId, Timestamp = DateTime.UtcNow, PositionSide = side };

        // --- Link-wide CopyingStopped (executor level) ---

        [Test]
        public async Task HandleEntryFilledAsync_LinkCopyingStopped_RejectsWithoutCreatingTradeOrOrder()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db, copyingStopped: true);

            var fixture = new ExecutorFixture(db);
            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
            Assert.That(await db.CopyTrades.AnyAsync(x => x.MasterOrderId == evt.ExchangeOrderId), Is.False, "CopyingStopped short-circuits before a CopyTrade row is even created");
        }

        [Test]
        public async Task HandleExitFilledAsync_LinkCopyingStopped_StillClosesExistingPosition()
        {
            // CopyingStopped only blocks new/enlarging entries - an already-open position must still be able
            // to wind down via the Master's own exit, otherwise "stop copying" would strand real money.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db, copyingStopped: true);

            db.CopyTrades.Add(new CopyTrade
            {
                CopyLinkId = linkId, MasterOrderId = "m1", Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy, MasterQty = 1m, MasterEntryPrice = 50000m, ChildQty = 1m, ChildEntryPrice = 50000m,
                Status = CopyTradeStatus.Copied, CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            var fixture = new ExecutorFixture(db);
            await fixture.Executor.HandleExitFilledAsync(groupId, linkId, new MasterEvent
            {
                GroupId = groupId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT",
                Type = MasterEventType.ExitFilled, Qty = 1m, Price = 51000m, PositionSide = SharedPositionSide.Long
            }, CancellationToken.None);

            var trade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == "m1");
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Closed));
        }

        // --- Per-position CopyLinkSymbolBlock (executor level) ---

        [Test]
        public async Task HandleEntryFilledAsync_SymbolBlocked_RejectsWithReasonCodeWithoutPlacingOrder()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db);
            db.CopyLinkSymbolBlocks.Add(new CopyLinkSymbolBlock { CopyLinkId = linkId, Symbol = "BTCUSDT", PositionSide = SharedPositionSide.Long, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var fixture = new ExecutorFixture(db);
            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
            var trade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Rejected));
            Assert.That(trade.RejectReasonCode, Is.EqualTo("SymbolCopyingStopped"));
        }

        [Test]
        public async Task HandleEntryFilledAsync_SymbolBlockedForOppositeSide_DoesNotBlockThisSide()
        {
            // Hedge mode: Long and Short are independent positions - a block on Short must not affect Long.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db);
            db.CopyLinkSymbolBlocks.Add(new CopyLinkSymbolBlock { CopyLinkId = linkId, Symbol = "BTCUSDT", PositionSide = SharedPositionSide.Short, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var fixture = new ExecutorFixture(db);
            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1));
            var trade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Copied));
        }

        [Test]
        public async Task HandleEntryFilledAsync_NoBlockForThisSymbol_EntersNormally()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db);

            var fixture = new ExecutorFixture(db);
            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1));
        }

        // --- Controller endpoints ---

        [Test]
        public async Task StopCopyingPositionAsync_CreatesBlockRow_ReflectedInGetPositionsAsync()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, childAccountId) = await SeedGroupWithLinkAsync(db);

            var fixture = new ControllerFixture(db, userId: 1);
            fixture.ExchangeState.PositionsFor(childAccountId).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 50000m });

            var stopResult = await fixture.Controller.StopCopyingPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);
            Assert.That(stopResult.Success, Is.True);

            Assert.That(await db.CopyLinkSymbolBlocks.CountAsync(), Is.EqualTo(1));

            var positions = await fixture.Controller.GetPositionsAsync(groupId, childAccountId);
            Assert.That(positions.Data!.Single().IsCopyingStopped, Is.True);
        }

        [Test]
        public async Task StopCopyingPositionAsync_CalledTwice_IsIdempotent()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, childAccountId) = await SeedGroupWithLinkAsync(db);
            var fixture = new ControllerFixture(db, userId: 1);

            await fixture.Controller.StopCopyingPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);
            await fixture.Controller.StopCopyingPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(await db.CopyLinkSymbolBlocks.CountAsync(), Is.EqualTo(1));
        }

        [Test]
        public async Task ResumeCopyingPositionAsync_RemovesBlockRow()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, childAccountId) = await SeedGroupWithLinkAsync(db);
            db.CopyLinkSymbolBlocks.Add(new CopyLinkSymbolBlock { CopyLinkId = linkId, Symbol = "BTCUSDT", PositionSide = SharedPositionSide.Long, CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var fixture = new ControllerFixture(db, userId: 1);
            var result = await fixture.Controller.ResumeCopyingPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            Assert.That(await db.CopyLinkSymbolBlocks.CountAsync(), Is.EqualTo(0));
        }

        [Test]
        public async Task ResumeCopyingPositionAsync_NoBlockExists_IsANoOp()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, _, childAccountId) = await SeedGroupWithLinkAsync(db);
            var fixture = new ControllerFixture(db, userId: 1);

            var result = await fixture.Controller.ResumeCopyingPositionAsync(groupId, "BTCUSDT", childAccountId, SharedPositionSide.Long);

            Assert.That(result.Success, Is.True);
            Assert.That(await db.CopyLinkSymbolBlocks.CountAsync(), Is.EqualTo(0));
        }

        // --- Link-wide UpdateLinkAsync CopyingStopped round-trip ---

        [Test]
        public async Task UpdateLinkAsync_SetsAndClearsCopyingStopped()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db);
            var fixture = new ControllerFixture(db, userId: 1);

            var request = new CryptoManager.Net.Models.Requests.UpdateCopyLinkRequest { Factor = 1.0m, CopyingStopped = true };
            var result = await fixture.Controller.UpdateLinkAsync(groupId, linkId, request);
            Assert.That(result.Success, Is.True);
            Assert.That((await db.CopyLinks.SingleAsync(x => x.Id == linkId)).CopyingStopped, Is.True);

            request.CopyingStopped = false;
            await fixture.Controller.UpdateLinkAsync(groupId, linkId, request);
            Assert.That((await db.CopyLinks.SingleAsync(x => x.Id == linkId)).CopyingStopped, Is.False);
        }
    }
}
