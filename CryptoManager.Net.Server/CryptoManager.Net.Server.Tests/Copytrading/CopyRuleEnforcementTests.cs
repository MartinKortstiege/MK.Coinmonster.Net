using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    /// <summary>
    /// Covers CopyLink.MinProfitRatePct/MinProfitAmount/MaxSlPct end to end - RuleEvaluator wired into
    /// HandleEntryFilledAsync/HandleEntryOrderPlacedAsync (CheckAndApplyRuleEvaluationAsync), the MaxSlPct
    /// ongoing cap in HandleTpSlEventAsync, and the Force-Copy override (ForceCopyRejectedTradeAsync). See
    /// doc/Feature Copytrading/FEATURE_Copytrading_Userstories.md US-5/US-6/US-7.
    /// </summary>
    public class CopyRuleEnforcementTests
    {
        private sealed class Fixture
        {
            public CopyTradeExecutor Executor { get; }
            public TrackerContext DbContext { get; }
            public FakeExchangeState ExchangeState { get; }

            public Fixture(TrackerContext dbContext)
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

        private static async Task<(int GroupId, int LinkId, int MasterAccountId, int ChildAccountId)> SeedGroupWithLinkAsync(
            TrackerContext db, decimal? minProfitRatePct = null, decimal? minProfitAmount = null, decimal? maxSlPct = null)
        {
            var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = 1, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = 1, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink
            {
                CopyGroupId = group.Id,
                ChildAccountId = child.Id,
                Factor = 1.0m,
                Enabled = true,
                RequiresManualSync = false,
                MinProfitRatePct = minProfitRatePct,
                MinProfitAmount = minProfitAmount,
                MaxSlPct = maxSlPct
            };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, master.Id, child.Id);
        }

        private static SharedPosition Position(string baseAsset, string quoteAsset, decimal size, decimal? entryPrice, SharedPositionSide side = SharedPositionSide.Long, decimal? tp = null, decimal? sl = null)
            => new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset), $"{baseAsset}{quoteAsset}", size, DateTime.UtcNow) { PositionSide = side, AverageOpenPrice = entryPrice, TakeProfitPrice = tp, StopLossPrice = sl };

        private static MasterEvent EntryEvent(int groupId, int masterAccountId, decimal qty, decimal price, SharedPositionSide side, string orderId = "master-order-1")
            => new MasterEvent { GroupId = groupId, MasterAccountId = masterAccountId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.EntryFilled, Qty = qty, Price = price, ExchangeOrderId = orderId, Timestamp = DateTime.UtcNow, PositionSide = side };

        [Test]
        public async Task HandleEntryFilledAsync_MinProfitRatePctViolated_RejectsAndPlacesNoOrder()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, _) = await SeedGroupWithLinkAsync(db, minProfitRatePct: 10m);

            var fixture = new Fixture(db);
            // Master's own TP implies only 3% profit - below the 10% threshold.
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, tp: 51500m));

            var evt = EntryEvent(groupId, masterAccountId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
            var trade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Rejected));
            Assert.That(trade.RejectReasonCode, Is.EqualTo(nameof(RuleCode.MinProfitRateNotMet)));
        }

        [Test]
        public async Task HandleEntryFilledAsync_MaxSlPctViolated_RejectsAndPlacesNoOrder()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, _) = await SeedGroupWithLinkAsync(db, maxSlPct: 5m);

            var fixture = new Fixture(db);
            // Master's own SL implies 15% risk - above the 5% cap.
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, sl: 42500m));

            var evt = EntryEvent(groupId, masterAccountId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
            var trade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Rejected));
            Assert.That(trade.RejectReasonCode, Is.EqualTo(nameof(RuleCode.MaxSlExceeded)));
        }

        [Test]
        public async Task HandleEntryFilledAsync_RulesPass_PlacesOrderNormally()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, _) = await SeedGroupWithLinkAsync(db, minProfitRatePct: 5m, maxSlPct: 10m);

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, tp: 55000m, sl: 47500m)); // 10% profit, 5% risk - both pass

            var evt = EntryEvent(groupId, masterAccountId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1));
            var trade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Copied));
        }

        [Test]
        public async Task HandleEntryFilledAsync_NoRulesConfigured_PlacesOrderNormally()
        {
            // Regression guard: a link with none of the 3 rule fields set must keep today's unconditional-copy behavior.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, _) = await SeedGroupWithLinkAsync(db);

            var fixture = new Fixture(db);
            // No Master position seeded at all - CheckAndApplyRuleEvaluationAsync must short-circuit before
            // ever resolving the Master account/client, since no rules are configured.

            var evt = EntryEvent(groupId, masterAccountId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task HandleEntryOrderPlacedAsync_RuleViolated_RejectsAndPlacesNoOrder()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, _) = await SeedGroupWithLinkAsync(db, minProfitRatePct: 10m);

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, tp: 51500m)); // 3% - below 10% threshold

            var evt = EntryEvent(groupId, masterAccountId, qty: 1m, price: 50000m, SharedPositionSide.Long, orderId: "master-limit-1");
            await fixture.Executor.HandleEntryOrderPlacedAsync(groupId, linkId, evt, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
            var trade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(trade.RejectReasonCode, Is.EqualTo(nameof(RuleCode.MinProfitRateNotMet)));
        }

        [Test]
        public async Task HandleTpSlEventAsync_MaxSlPctExceeded_CapsChildSlInsteadOfFollowingMaster()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, _) = await SeedGroupWithLinkAsync(db, maxSlPct: 10m);

            var fixture = new Fixture(db);
            // MaxSlPct is configured, so the entry-time rule check needs a Master SL to evaluate against -
            // 5% here, comfortably within the 10% cap, so the initial entry itself isn't rejected.
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, sl: 47500m));
            var entryEvt = EntryEvent(groupId, masterAccountId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, entryEvt, isFollowupBuildout: false, CancellationToken.None);
            var afterEntry = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == entryEvt.ExchangeOrderId);
            Assert.That(afterEntry.ChildEntryPrice, Is.EqualTo(50000m));

            // Master moves its SL to imply a 20% risk on the Child's own entry (ratio-translated) - MaxSlPct
            // caps it to 10% instead of following.
            await fixture.Executor.HandleTpSlEventAsync(groupId, linkId, new MasterEvent
            {
                GroupId = groupId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT",
                Type = MasterEventType.SlSet, Price = 800m, MasterEntryPrice = 1000m, PositionSide = SharedPositionSide.Long
            }, CancellationToken.None);

            var afterSl = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == entryEvt.ExchangeOrderId);
            Assert.That(afterSl.SlPrice, Is.EqualTo(45000m), "capped at 10% risk (50000 * 0.90), not the uncapped 20% (40000)");
        }

        [Test]
        public async Task HandleTpSlEventAsync_MaxSlPctNotExceeded_FollowsMasterUncapped()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, _) = await SeedGroupWithLinkAsync(db, maxSlPct: 30m);

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, sl: 47500m)); // 5% - within the 30% cap
            var entryEvt = EntryEvent(groupId, masterAccountId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, entryEvt, isFollowupBuildout: false, CancellationToken.None);

            // Same 20% move as above, but the cap (30%) isn't exceeded this time.
            await fixture.Executor.HandleTpSlEventAsync(groupId, linkId, new MasterEvent
            {
                GroupId = groupId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT",
                Type = MasterEventType.SlSet, Price = 800m, MasterEntryPrice = 1000m, PositionSide = SharedPositionSide.Long
            }, CancellationToken.None);

            var afterSl = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == entryEvt.ExchangeOrderId);
            Assert.That(afterSl.SlPrice, Is.EqualTo(40000m), "uncapped - the raw Master-derived value");
        }

        [Test]
        public async Task ForceCopyRejectedTradeAsync_RuleRejectedTrade_PlacesOrderBypassingRules()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, _) = await SeedGroupWithLinkAsync(db, minProfitRatePct: 10m);

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1m, 50000m, tp: 51500m)); // 3% - rejected

            var evt = EntryEvent(groupId, masterAccountId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);
            var rejected = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(rejected.Status, Is.EqualTo(CopyTradeStatus.Rejected));
            Assert.That(fixture.ExchangeState.Orders, Is.Empty);

            var (success, error) = await fixture.Executor.ForceCopyRejectedTradeAsync(rejected.Id, CancellationToken.None);

            Assert.That(success, Is.True);
            Assert.That(error, Is.Null);
            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1), "Force-Copy must bypass rule evaluation and actually place the order");
            var forced = await db.CopyTrades.SingleAsync(x => x.Id == rejected.Id);
            Assert.That(forced.Status, Is.EqualTo(CopyTradeStatus.Copied));
        }

        [Test]
        public async Task ForceCopyRejectedTradeAsync_NonRuleRejectionReason_RefusesAndPlacesNoOrder()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _, _) = await SeedGroupWithLinkAsync(db);

            var trade = new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = "master-order-x",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 1m,
                MasterEntryPrice = 50000m,
                Status = CopyTradeStatus.Rejected,
                RejectReasonCode = "DailyLimit",
                CreatedAt = DateTime.UtcNow
            };
            db.CopyTrades.Add(trade);
            await db.SaveChangesAsync();

            var fixture = new Fixture(db);
            var (success, error) = await fixture.Executor.ForceCopyRejectedTradeAsync(trade.Id, CancellationToken.None);

            Assert.That(success, Is.False);
            Assert.That(error, Is.Not.Null);
            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
        }
    }
}
