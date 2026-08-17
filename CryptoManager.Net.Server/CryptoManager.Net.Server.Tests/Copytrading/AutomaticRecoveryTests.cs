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
    /// Covers CopyLink.OutOfSyncRecoveryMode == Automatic: CopyTradeExecutor.EvaluateAutomaticRecoveryAsync,
    /// wired into the same RequiresManualSync gate HandleEntryFilledAsync/HandleEntryOrderPlacedAsync already
    /// had (Manual mode's behavior, tested here too, must stay unchanged).
    /// </summary>
    public class AutomaticRecoveryTests
    {
        private sealed class Fixture
        {
            public CopyTradeExecutor Executor { get; }
            public TrackerContext DbContext { get; }
            public FakeExchangeState ExchangeState { get; }

            public Fixture(TrackerContext dbContext, Dictionary<string, string?>? configOverrides = null)
            {
                DbContext = dbContext;
                ExchangeState = new FakeExchangeState();
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(configOverrides ?? []).Build();
                var accountResolver = new AccountResolver(dbContext);
                var copyJournal = new CopyJournal(dbContext);
                var clientFactory = new FakeChildTradingClientFactory(ExchangeState);
                var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
                Executor = new CopyTradeExecutor(dbContext, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance, new PositionCloseNotifier(dbContext, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance));
            }
        }

        private static SharedPosition Position(string baseAsset, string quoteAsset, decimal size, decimal? entryPrice, SharedPositionSide side = SharedPositionSide.Long)
            => new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset), $"{baseAsset}{quoteAsset}", size, DateTime.UtcNow) { PositionSide = side, AverageOpenPrice = entryPrice };

        private static async Task<(int GroupId, int LinkId, int MasterAccountId, int ChildAccountId)> SeedGroupWithLinkAsync(
            TrackerContext db, CopyLinkRecoveryMode recoveryMode, decimal factor = 1.0m, bool requiresManualSync = true, DateTime? requiresManualSyncSince = null)
        {
            var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = 1, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = 1, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = factor, Enabled = true, RequiresManualSync = requiresManualSync, RequiresManualSyncSince = requiresManualSyncSince, OutOfSyncRecoveryMode = recoveryMode };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, master.Id, child.Id);
        }

        private static MasterEvent EntryEvent(int groupId, int masterAccountId, decimal qty, decimal price, string orderId = "master-order-1")
            => new MasterEvent { GroupId = groupId, MasterAccountId = masterAccountId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.EntryFilled, Qty = qty, Price = price, ExchangeOrderId = orderId, Timestamp = DateTime.UtcNow, PositionSide = SharedPositionSide.Long };

        [Test]
        public async Task ChildFlat_FillPriceBetterThanMasterAverage_OpensAtFullTargetSize()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, CopyLinkRecoveryMode.Automatic);

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1.0m, 50000m));
            // Child is flat - no position seeded.

            var evt = EntryEvent(groupId, masterAccountId, qty: 1.0m, price: 49000m); // lower than Master's 50000 avg -> better for a Long
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1));
            Assert.That(fixture.ExchangeState.Orders[0].Quantity, Is.EqualTo(1.0m));

            var triggerTrade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(triggerTrade.Status, Is.EqualTo(CopyTradeStatus.Rejected));
            Assert.That(triggerTrade.RejectReasonCode, Is.EqualTo("AutoRecoverySynced"));

            // See PLAN_MasterChild_Row_Linking.md - every CopyTrade-creation site (including this one, even
            // a Rejected outcome) links to a real MasterTrade row, not just whatever synthetic marker ends
            // up in MasterOrderId, so the reconciliation view can merge Master/Child rows into one line.
            Assert.That(triggerTrade.MasterTradeId, Is.Not.Null);
            var masterTrade = await db.MasterTrades.SingleAsync(x => x.Id == triggerTrade.MasterTradeId);
            Assert.That(masterTrade.Symbol, Is.EqualTo("BTCUSDT"));
        }

        [Test]
        public async Task ChildFlat_FillPriceWorseThanMasterAverage_StaysRejectedNoOrderPlaced()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, CopyLinkRecoveryMode.Automatic);

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1.0m, 50000m));

            var evt = EntryEvent(groupId, masterAccountId, qty: 1.0m, price: 51000m); // higher than 50000 -> worse for a Long
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Is.Empty);

            var triggerTrade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(triggerTrade.Status, Is.EqualTo(CopyTradeStatus.Rejected));
            Assert.That(triggerTrade.RejectReasonCode, Is.EqualTo("AutoRecoveryWaitingForBetterPrice"));

            var link = await db.CopyLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.RequiresManualSync, Is.True); // stays flagged - still waiting
        }

        [Test]
        public async Task ChildFlat_OldEnoughGap_TolerancePermitsASlightlyWorsePrice_SyncsAndJournalsTolerance()
        {
            // Same shape as ChildFlat_FillPriceWorseThanMasterAverage_StaysRejectedNoOrderPlaced, except this
            // link has been stuck at RequiresManualSync for the full default ramp (24h) already - full default
            // tolerance (2%) should now be in play, and a price only slightly worse than the Master's own
            // entry must be accepted instead of waiting forever for one that may never come back.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, CopyLinkRecoveryMode.Automatic, requiresManualSyncSince: DateTime.UtcNow.AddHours(-30));

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1.0m, 50000m));

            var evt = EntryEvent(groupId, masterAccountId, qty: 1.0m, price: 50500m); // 1% worse than 50000 - within the 2% cap, rejected without tolerance
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1));
            Assert.That(fixture.ExchangeState.Orders[0].Quantity, Is.EqualTo(1.0m));

            var triggerTrade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(triggerTrade.RejectReasonCode, Is.EqualTo("AutoRecoverySynced"));
        }

        [Test]
        public async Task ChildFlat_JustFlagged_ToleranceStillZero_WorsePriceStaysRejected()
        {
            // Complements the null-Since case above: an explicit, just-now Since must behave identically to
            // no Since at all - the ramp only grants tolerance over time, never immediately.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, CopyLinkRecoveryMode.Automatic, requiresManualSyncSince: DateTime.UtcNow);

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1.0m, 50000m));

            var evt = EntryEvent(groupId, masterAccountId, qty: 1.0m, price: 50500m); // same 1% gap as the tolerant test above
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Is.Empty);

            var triggerTrade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(triggerTrade.RejectReasonCode, Is.EqualTo("AutoRecoveryWaitingForBetterPrice"));
        }

        [Test]
        public async Task ChildPartiallySized_EnlargingWouldImproveBlendedAverage_EnlargedToFullTargetSize()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, CopyLinkRecoveryMode.Automatic);

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 2.0m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1.0m, 52000m));

            // gap = 2.0 - 1.0 = 1.0 @ 48000 -> blended = (1.0*52000 + 1.0*48000) / 2.0 = 50000, better than 52000 for a Long.
            var evt = EntryEvent(groupId, masterAccountId, qty: 1.0m, price: 48000m);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1));
            Assert.That(fixture.ExchangeState.Orders[0].Quantity, Is.EqualTo(1.0m)); // the gap, bringing Child to 2.0 total

            var triggerTrade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(triggerTrade.RejectReasonCode, Is.EqualTo("AutoRecoverySynced"));
        }

        [Test]
        public async Task ChildPartiallySized_EnlargingWouldWorsenBlendedAverage_StaysRejectedNoOrderPlaced()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, CopyLinkRecoveryMode.Automatic);

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 2.0m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 1.0m, 52000m));

            // gap = 1.0 @ 60000 -> blended = (1.0*52000 + 1.0*60000) / 2.0 = 56000, worse than 52000 for a Long.
            var evt = EntryEvent(groupId, masterAccountId, qty: 1.0m, price: 60000m);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Is.Empty);

            var triggerTrade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(triggerTrade.RejectReasonCode, Is.EqualTo("AutoRecoveryWaitingForBetterPrice"));
        }

        [Test]
        public async Task ReconcileAutoRecoveryEvent_ReEvaluatedOnceMasterAveragePriceTurnsFavorable_NotTreatedAsDuplicate()
        {
            // Regression guard for the live-found bug: PositionReconciliationService.TryOpportunisticAutomaticRecoveryAsync
            // republishes a synthetic EntryFilled event (ExchangeOrderId prefixed "reconcile-autorecovery|")
            // with the SAME id every sweep for as long as Master's position size doesn't change.
            // HandleEntryFilledAsync now skips the (CopyLinkId, MasterOrderId) CopyTrade lookup entirely for
            // this id shape (see its own doc comment for the two live bugs that lookup caused) and calls
            // EvaluateAutomaticRecoveryAsync directly every time - an unfavorable attempt leaves no CopyTrade
            // row at all (nothing to "use up"), so a later, favorable re-publish of the exact same id always
            // gets a fresh look. Simulates that: same evt fired twice, Master's live average price moves
            // favorably in between.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, CopyLinkRecoveryMode.Automatic);

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1.0m, 50000m));

            var evt = EntryEvent(groupId, masterAccountId, qty: 1.0m, price: 51000m, orderId: "reconcile-autorecovery|BTCUSDT|Long|1"); // worse than 50000 -> unfavorable
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
            Assert.That(await db.CopyTrades.AnyAsync(x => x.MasterOrderId == evt.ExchangeOrderId), Is.False,
                "an unfavorable reconciliation ping must leave no row behind to collide with a later, favorable re-publish of the same id");

            // Master's own average moved (further trading, unrelated to this stale event's own fixed price) -
            // the SAME 51000 fill is now favorable relative to Master's NEW 52000 average.
            fixture.ExchangeState.PositionsFor(masterAccountId).Clear();
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1.0m, 52000m));

            // Same ExchangeOrderId as before - exactly what a real re-publish of the same synthetic event looks like.
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1), "the re-evaluation should have placed a real order instead of being silently swallowed as a duplicate");

            var afterSecondAttempt = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(afterSecondAttempt.Status, Is.EqualTo(CopyTradeStatus.Copied));
        }

        [Test]
        public async Task ReconcileAutoRecoveryEvent_MatchesUnrelatedOldRejectedRowForSameSymbol_StillSyncsRealPosition()
        {
            // Regression guard for a second live-found bug: a reconcile-autorecovery id can collide with an
            // old, terminally-Rejected CopyTrade row from a completely different code path (e.g. a
            // BOOTSTRAP-era MinOrderSize rejection) that happens to share the same MasterOrderId string,
            // while the position's actual currently-open row lives under a different id entirely. Since
            // HandleEntryFilledAsync no longer looks the row up by MasterOrderId for this event shape at all,
            // that old row's mere existence/status must never block the real sync.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, CopyLinkRecoveryMode.Automatic);

            var evt = EntryEvent(groupId, masterAccountId, qty: 2.0m, price: 49000m, orderId: "reconcile-autorecovery|BTCUSDT|Long|2");

            // An old, unrelated, terminally-Rejected row that happens to share this exact MasterOrderId string.
            db.CopyTrades.Add(new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = evt.ExchangeOrderId,
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 2.0m,
                Status = CopyTradeStatus.Rejected,
                RejectReasonCode = "MinOrderSize",
                CreatedAt = DateTime.UtcNow.AddDays(-6)
            });
            // The real, currently-open position - a different MasterOrderId, exactly like a BOOTSTRAP row.
            db.CopyTrades.Add(new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = "BOOTSTRAP-1-BTCUSDT-Long-1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 1.0m,
                ChildQty = 0.5m,
                ChildEntryPrice = 50000m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow.AddDays(-2)
            });
            await db.SaveChangesAsync();

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 2.0m, 50000m));
            fixture.ExchangeState.PositionsFor(childAccountId).Add(Position("BTC", "USDT", 0.5m, 50000m));

            // gap = 2.0 - 0.5 = 1.5 @ 49000 -> blended = (0.5*50000 + 1.5*49000)/2.0 = 49250, better than 50000 for a Long.
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1), "the old, unrelated Rejected row must not have blocked the real top-up");
            Assert.That(fixture.ExchangeState.Orders[0].Quantity, Is.EqualTo(1.5m));

            var realTrade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == "BOOTSTRAP-1-BTCUSDT-Long-1");
            Assert.That(realTrade.Status, Is.EqualTo(CopyTradeStatus.Copied), "the real position's row must stay Copied, not get overwritten");
            Assert.That(realTrade.ChildQty, Is.EqualTo(2.0m));
        }

        [Test]
        public async Task AutoRecoverySynced_SameEventFiredAgain_StillTreatedAsDuplicate()
        {
            // Regression guard the other way: a genuinely finished outcome (the recovery already succeeded)
            // must still be treated as a duplicate on a repeat publish - only "AutoRecoveryWaitingForBetterPrice"
            // gets the special re-evaluation treatment above.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, CopyLinkRecoveryMode.Automatic);

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1.0m, 50000m));

            var evt = EntryEvent(groupId, masterAccountId, qty: 1.0m, price: 49000m); // favorable -> synced immediately
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1));

            // Republish of the exact same (already-handled) event - e.g. a duplicate delivery.
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Has.Count.EqualTo(1), "a genuinely finished recovery must not place a second order on a repeat publish");
        }

        [Test]
        public async Task ManualMode_StillRejectsOutrightRegardlessOfPrice()
        {
            // Regression guard: Manual (the default) must keep today's behavior unchanged - never calls
            // EvaluateAutomaticRecoveryAsync at all, even when the price would otherwise be favorable.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, CopyLinkRecoveryMode.Manual);

            var fixture = new Fixture(db);
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1.0m, 50000m));

            var evt = EntryEvent(groupId, masterAccountId, qty: 1.0m, price: 40000m); // clearly favorable, must not matter for Manual
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.Orders, Is.Empty);

            var triggerTrade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(triggerTrade.RejectReasonCode, Is.EqualTo("ManualSyncRequired"));
        }

        [Test]
        public async Task ExitEvent_RunsUnconditionallyRegardlessOfRecoveryModeOrFlag()
        {
            // Regression guard: HandleExitFilledAsync must never consult RequiresManualSync/recovery mode -
            // exits/loss-avoidance always run, exactly as before this feature existed.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, childAccountId) = await SeedGroupWithLinkAsync(db, CopyLinkRecoveryMode.Automatic);

            var fixture = new Fixture(db);
            var openTrade = new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = "master-entry-1",
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                MasterQty = 1.0m,
                MasterEntryPrice = 50000m,
                ChildQty = 1.0m,
                ChildEntryPrice = 50000m,
                Status = CopyTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            };
            db.CopyTrades.Add(openTrade);
            await db.SaveChangesAsync();

            var exitEvent = new MasterEvent { GroupId = groupId, MasterAccountId = masterAccountId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.ExitFilled, Qty = 1.0m, Price = 51000m, ExchangeOrderId = "master-exit-1", Timestamp = DateTime.UtcNow, PositionSide = SharedPositionSide.Long };
            await fixture.Executor.HandleExitFilledAsync(groupId, linkId, exitEvent, CancellationToken.None);

            var trade = await db.CopyTrades.SingleAsync(x => x.Id == openTrade.Id);
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Closed));
        }

        [Test]
        public async Task SyncChildToMasterAsync_ManualSyncOpensNewChildPosition_LinksToRealMasterTrade()
        {
            // The manual "Copy"/"Sync" dashboard button (CopyController -> this method) is one of the four
            // CopyTrade-creation sites that used to leave its row disconnected from the real Master trade
            // (MasterOrderId was CopyOrderIds.BuildManual's own CPY-... id, unrelated to any Master order) -
            // see PLAN_MasterChild_Row_Linking.md, confirmed live on CoinTech02/ADAUSDT.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId, _) = await SeedGroupWithLinkAsync(db, CopyLinkRecoveryMode.Manual);

            var fixture = new Fixture(db);
            fixture.ExchangeState.Rules.Add(new SymbolRules("BTC", "USDT", true, 0.0001m, 5m, 0.0001m, 4));
            fixture.ExchangeState.PositionsFor(masterAccountId).Add(Position("BTC", "USDT", 1.0m, 50000m));
            // Child left flat - a manual sync from nothing, same as the live ADAUSDT case.

            var (outcome, error) = await fixture.Executor.SyncChildToMasterAsync(groupId, linkId, "BTCUSDT", SharedPositionSide.Long, isAutomatic: false, CancellationToken.None);

            Assert.That(outcome, Is.EqualTo(SyncOutcome.Synced));
            Assert.That(error, Is.Null);

            var trade = await db.CopyTrades.SingleAsync(x => x.CopyLinkId == linkId && x.Symbol == "BTCUSDT");
            Assert.That(trade.MasterOrderId, Does.StartWith(CopyOrderIds.Prefix), "still the manual-sync ClientOrderId scheme, unchanged");
            Assert.That(trade.MasterTradeId, Is.Not.Null);
            var masterTrade = await db.MasterTrades.SingleAsync(x => x.Id == trade.MasterTradeId);
            Assert.That(masterTrade.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(masterTrade.PositionSide, Is.EqualTo(SharedPositionSide.Long));
        }
    }
}
