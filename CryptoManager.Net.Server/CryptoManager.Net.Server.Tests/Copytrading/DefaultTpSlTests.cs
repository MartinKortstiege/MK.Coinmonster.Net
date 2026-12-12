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
    /// Covers CopyLink.DefaultTpPct/DefaultSlPct - CopyTradeExecutor.ApplyDefaultTpSlFallbackAsync, called
    /// from HandleEntryFilledAsync right after a fresh (non-followup-buildout) Child fill confirms.
    /// </summary>
    public class DefaultTpSlTests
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
                // Required for the normal (non-recovery) entry path - VolumeCalculator.CalculateAsync rejects
                // as SymbolNotTradable without a matching rule, which would otherwise leave the trade Rejected
                // before ever reaching the fill/TP-SL-fallback logic under test here.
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
            TrackerContext db, decimal? defaultTpPct = null, decimal? defaultSlPct = null, TradingMode mode = TradingMode.PerpetualLinear)
        {
            var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            var child = new UserApiKey { UserId = 1, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.AddRange(master, child);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = 1, Name = "G", MasterAccountId = master.Id, MasterTradingMode = mode, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = child.Id, Factor = 1.0m, Enabled = true, DefaultTpPct = defaultTpPct, DefaultSlPct = defaultSlPct };
            db.CopyLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, master.Id);
        }

        private static MasterEvent EntryEvent(int groupId, decimal qty, decimal price, SharedPositionSide side, string orderId = "master-order-1")
            => new MasterEvent { GroupId = groupId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Type = MasterEventType.EntryFilled, Qty = qty, Price = price, ExchangeOrderId = orderId, Timestamp = DateTime.UtcNow, PositionSide = side };

        [Test]
        public async Task HandleEntryFilledAsync_LongWithBothThresholds_SetsTpAboveAndSlBelowEntry()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db, defaultTpPct: 10m, defaultSlPct: 5m);

            var fixture = new Fixture(db);
            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(2));

            var trade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(trade.ChildEntryPrice, Is.EqualTo(50000m));
            Assert.That(trade.TpPrice, Is.EqualTo(55000m)); // 50000 * 1.10
            Assert.That(trade.SlPrice, Is.EqualTo(47500m)); // 50000 * 0.95
        }

        [Test]
        public async Task HandleEntryFilledAsync_ShortWithBothThresholds_SetsTpBelowAndSlAboveEntry()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db, defaultTpPct: 10m, defaultSlPct: 5m);

            var fixture = new Fixture(db);
            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Short);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            var trade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(trade.TpPrice, Is.EqualTo(45000m)); // 50000 * 0.90 - a Short profits on the way down
            Assert.That(trade.SlPrice, Is.EqualTo(52500m)); // 50000 * 1.05 - a Short loses on the way up
        }

        [Test]
        public async Task HandleEntryFilledAsync_OnlyTpConfigured_SetsOnlyTp()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db, defaultTpPct: 10m);

            var fixture = new Fixture(db);
            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(1));
            var trade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(trade.TpPrice, Is.EqualTo(55000m));
            Assert.That(trade.SlPrice, Is.Null);
        }

        [Test]
        public async Task HandleEntryFilledAsync_NoThresholdsConfigured_NoTpSlCallMade()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db);

            var fixture = new Fixture(db);
            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(0));
            var trade = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == evt.ExchangeOrderId);
            Assert.That(trade.TpPrice, Is.Null);
            Assert.That(trade.SlPrice, Is.Null);
        }

        [Test]
        public async Task HandleEntryFilledAsync_FollowupBuildout_SkipsFallback()
        {
            // A buildout adds to an already-open (and already-protected) position - re-applying the fallback
            // here would incorrectly clobber whatever TP/SL (fallback or Master-set) is already active.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db, defaultTpPct: 10m, defaultSlPct: 5m);

            var fixture = new Fixture(db);
            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: true, CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(0));
        }

        [Test]
        public async Task HandleEntryFilledAsync_SpotMode_SkipsFallback()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, _) = await SeedGroupWithLinkAsync(db, defaultTpPct: 10m, defaultSlPct: 5m, mode: TradingMode.Spot);

            var fixture = new Fixture(db);
            var evt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout: false, CancellationToken.None);

            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(0));
        }

        [Test]
        public async Task HandleTpSlEventAsync_MasterSetsOwnTpAfterFallback_OverridesFallbackValue()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var (groupId, linkId, masterAccountId) = await SeedGroupWithLinkAsync(db, defaultTpPct: 10m);

            var fixture = new Fixture(db);
            var entryEvt = EntryEvent(groupId, qty: 1m, price: 50000m, SharedPositionSide.Long);
            await fixture.Executor.HandleEntryFilledAsync(groupId, linkId, entryEvt, isFollowupBuildout: false, CancellationToken.None);

            var afterFallback = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == entryEvt.ExchangeOrderId);
            Assert.That(afterFallback.TpPrice, Is.EqualTo(55000m)); // fallback value

            // Master now sets its own TP at 52000 (its own entry was also 50000, so a 4% offset).
            await fixture.Executor.HandleTpSlEventAsync(groupId, linkId, new MasterEvent
            {
                GroupId = groupId, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT",
                Type = MasterEventType.TpSet, Price = 52000m, MasterEntryPrice = 50000m, PositionSide = SharedPositionSide.Long
            }, CancellationToken.None);

            var afterMaster = await db.CopyTrades.SingleAsync(x => x.MasterOrderId == entryEvt.ExchangeOrderId);
            Assert.That(afterMaster.TpPrice, Is.EqualTo(52000m), "Master's own TP must override the fallback value");
        }
    }
}
