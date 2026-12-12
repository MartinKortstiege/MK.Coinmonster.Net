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
    /// Covers CopyLink.MaxLeverage - CopyTradeExecutor.TryApplyMaxLeverageAsync, called right before a fresh
    /// Child entry order is placed (HandleEntryFilledAsync's Market path; HandleEntryOrderPlacedAsync's Limit
    /// mirror path is the same helper, not separately covered here) and, since the CoinTech03/Copy03 JTOUSDT
    /// live finding, also right before SyncChildToMasterAsync's opening/enlarging order (covered below).
    /// </summary>
    public class MaxLeverageTests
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

        private static async Task<(int GroupId, int LinkId, int MasterAccountId)> SeedGroupWithLinkAsync(
            TrackerContext db, decimal? maxLeverage, TradingMode mode = TradingMode.PerpetualLinear)
        {
            var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = 1, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = 1, Name = "G", MasterAccountId = master.Id, MasterTradingMode = mode, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1.0m, Enabled = true, MaxLeverage = maxLeverage };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, master.Id);
        }

        private static MasterEvent EntryEvent(int groupId, decimal qty, decimal price, SharedPositionSide side, string orderId = "master-order-1")
            => new MasterEvent { GroupId = groupId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.EntryFilled, Qty = qty, Price = price, ExchangeOrderId = orderId, Timestamp = DateTime.UtcNow, PositionSide = side };

        private static void SeedMasterPosition(FakeExchangeState state, int masterAccountId, SharedPositionSide side, decimal leverage)
        {
            var position = new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 1m, DateTime.UtcNow)
            {
                PositionSide = side,
                Leverage = leverage
            };
            state.PositionsFor(masterAccountId).Add(position);
        }

        [Test]
        public async Task HandleEntryFilledAsync_MasterLeverageBelowCap_CopiesMasterLeverage()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, maxLeverage: 50m);

            var fixture = new Fixture(db);
            SeedMasterPosition(fixture.ExchangeState, masterAccountId, SharedPositionSide.Long, leverage: 20m);

            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetLeverageCalls, Has.Count.EqualTo(1));
            Assert.That(fixture.ExchangeState.SetLeverageCalls[0].Leverage, Is.EqualTo(20m));
        }

        [Test]
        public async Task HandleEntryFilledAsync_MasterLeverageAboveCap_CapsAtConfiguredMax()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, maxLeverage: 50m);

            var fixture = new Fixture(db);
            SeedMasterPosition(fixture.ExchangeState, masterAccountId, SharedPositionSide.Long, leverage: 75m);

            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetLeverageCalls, Has.Count.EqualTo(1));
            Assert.That(fixture.ExchangeState.SetLeverageCalls[0].Leverage, Is.EqualTo(50m));
        }

        [Test]
        public async Task HandleEntryFilledAsync_MasterLeverageUnknown_FallsBackToConfiguredCap()
        {
            // No Master position seeded at all - GetPositionsAsync returns empty, masterLeverage stays null.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db, maxLeverage: 50m);

            var fixture = new Fixture(db);
            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetLeverageCalls, Has.Count.EqualTo(1));
            Assert.That(fixture.ExchangeState.SetLeverageCalls[0].Leverage, Is.EqualTo(50m));
        }

        [Test]
        public async Task HandleEntryFilledAsync_NoMaxLeverageConfigured_NeverCallsSetLeverage()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, maxLeverage: null);

            var fixture = new Fixture(db);
            SeedMasterPosition(fixture.ExchangeState, masterAccountId, SharedPositionSide.Long, leverage: 20m);

            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetLeverageCalls, Is.Empty);
        }

        [Test]
        public async Task HandleEntryFilledAsync_SpotMode_NeverCallsSetLeverage()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db, maxLeverage: 50m, mode: TradingMode.Spot);

            var fixture = new Fixture(db);
            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetLeverageCalls, Is.Empty);
        }

        [Test]
        public async Task HandleEntryFilledAsync_ResumedOrder_DoesNotCallSetLeverageAgain()
        {
            // Simulates a crash-restart: the CopyTrade row already has a ChildEntryOrderId from an earlier
            // run (leverage was already set then) - HandleEntryFilledAsync's resume branch must only poll for
            // the fill, never re-derive/re-apply leverage.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, maxLeverage: 50m);

            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);

            db.CopyTrades.Add(new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = evt.ExchangeOrderId,
                Symbol = evt.Symbol,
                BaseAsset = evt.BaseAsset,
                QuoteAsset = evt.QuoteAsset,
                Side = SharedOrderSide.Buy,
                MasterQty = 1m,
                MasterEntryPrice = 50000m,
                ChildQty = 1m,
                ChildEntryOrderId = "already-placed-order",
                Status = CopyTradeStatus.Pending,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();

            var fixture = new Fixture(db);
            SeedMasterPosition(fixture.ExchangeState, masterAccountId, SharedPositionSide.Long, leverage: 20m);
            fixture.ExchangeState.Orders.Add(new FakeOrder
            {
                OrderId = "already-placed-order",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                Status = SharedOrderStatus.Filled,
                AveragePrice = 50000m,
                Quantity = 1m
            });

            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetLeverageCalls, Is.Empty);
        }

        [Test]
        public async Task HandleEntryFilledAsync_SetLeverageFails_JournalsWarningButStillCopiesTrade()
        {
            // Most commonly: the exchange rejects a leverage change while a position is already open on that
            // symbol (even the opposite side) - confirmed live via CoinTech03/Copy03 (Bybit HYPE): a
            // pre-existing Short at 10x silently kept a fresh Long entry at 10x instead of the configured cap,
            // with no visibility anywhere except the server log. This asserts the new Warning-level journal
            // entry, and that the failure still doesn't block the copy trade itself.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, maxLeverage: 100m);

            var fixture = new Fixture(db);
            SeedMasterPosition(fixture.ExchangeState, masterAccountId, SharedPositionSide.Long, leverage: 50m);
            fixture.ExchangeState.NextSetLeverageShouldFail = true;

            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetLeverageCalls, Has.Count.EqualTo(1));
            var trade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Copied), "leverage-set failure must not block the copy trade itself");

            var journalEntry = await db.CopyJournalEntries.SingleAsync(x => x.EventType == CopyJournalEventType.LeverageSetFailed);
            Assert.That(journalEntry.Level, Is.EqualTo(CopyJournalLevel.Warning));
            Assert.That(journalEntry.CopyTradeId, Is.EqualTo(trade.Id));
        }

        [Test]
        public async Task SyncChildToMasterAsync_ChildFlat_AppliesMaxLeverage()
        {
            // Regression guard for the live-found gap: TryApplyMaxLeverageAsync was only wired into the two
            // fresh-entry paths - a position opened purely via SyncChildToMasterAsync (the manual "Sync"
            // button, and every automatic reconciliation top-up) never once applied MaxLeverage. Confirmed
            // live on CoinTech03/Copy03 JTOUSDT: that link was almost always topped up via reconciliation
            // rather than a fresh fill, so it stayed stuck at 10x despite a 100x cap.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, maxLeverage: 100m);

            var fixture = new Fixture(db);
            SeedMasterPosition(fixture.ExchangeState, masterAccountId, SharedPositionSide.Long, leverage: 50m);

            var (outcome, error) = await fixture.Executor.SyncChildToMasterAsync(groupId, linkId, "BTCUSDT", SharedPositionSide.Long, isAutomatic: true, CancellationToken.None);

            Assert.That(outcome, Is.EqualTo(SyncOutcome.Synced));
            Assert.That(error, Is.Null);
            Assert.That(fixture.ExchangeState.SetLeverageCalls, Has.Count.EqualTo(1));
            Assert.That(fixture.ExchangeState.SetLeverageCalls[0].Leverage, Is.EqualTo(50m));
        }

        [Test]
        public async Task SyncChildToMasterAsync_PureReduction_NeverCallsSetLeverage()
        {
            // A reduction has nothing to open at a new leverage - also avoids a pointless SetLeverageAsync
            // call the exchange would likely reject anyway (a position is already open on this symbol).
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, maxLeverage: 100m);
            var childAccountId = (await db.CopyLinks.SingleAsync(x => x.Id == linkId)).ChildAccountId;

            var fixture = new Fixture(db);
            SeedMasterPosition(fixture.ExchangeState, masterAccountId, SharedPositionSide.Long, leverage: 50m); // Master holds 1.0
            fixture.ExchangeState.PositionsFor(childAccountId).Add(new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, "BTC", "USDT"), "BTCUSDT", 2.0m, DateTime.UtcNow) { PositionSide = SharedPositionSide.Long, AverageOpenPrice = 50000m });

            var (outcome, error) = await fixture.Executor.SyncChildToMasterAsync(groupId, linkId, "BTCUSDT", SharedPositionSide.Long, isAutomatic: true, CancellationToken.None);

            Assert.That(outcome, Is.EqualTo(SyncOutcome.Synced));
            Assert.That(error, Is.Null);
            Assert.That(fixture.ExchangeState.SetLeverageCalls, Is.Empty);
        }

        [TestCase(20, 50, 20)]
        [TestCase(75, 50, 50)]
        [TestCase(50, 50, 50)]
        public void ResolveDesiredLeverage_MasterKnown_ReturnsMinOfMasterAndCap(decimal masterLeverage, decimal configuredMax, decimal expected)
        {
            Assert.That(CopyTradeExecutor.ResolveDesiredLeverage(configuredMax, masterLeverage), Is.EqualTo(expected));
        }

        [Test]
        public void ResolveDesiredLeverage_MasterUnknown_ReturnsConfiguredCap()
        {
            Assert.That(CopyTradeExecutor.ResolveDesiredLeverage(50m, null), Is.EqualTo(50m));
        }
    }
}
