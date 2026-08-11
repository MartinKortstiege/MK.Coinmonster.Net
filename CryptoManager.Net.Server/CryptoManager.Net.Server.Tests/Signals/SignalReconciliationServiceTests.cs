using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Services;
using CryptoManager.Net.Signals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for SignalReconciliationService (ST-6): a read-only safety net that only ever sets
    /// SignalLink.RequiresManualSync or marks a SignalTrade Closed as pure bookkeeping - it must NEVER place
    /// an order or touch a Child's live TP/SL (see the class's own doc comment for why). Every test that
    /// exercises a divergence path also asserts the Fake exchange saw zero order/TP-SL mutation calls, to
    /// keep that contract regression-proof rather than just implied by the production code's structure.</summary>
    public class SignalReconciliationServiceTests
    {
        private sealed class Fixture : IDisposable
        {
            public SignalReconciliationService Service { get; }
            public FakeExchangeState ExchangeState { get; }
            public TestDbContextFactory DbContextFactory { get; }
            public IServiceHeartbeatTracker HeartbeatTracker { get; } = new ServiceHeartbeatTracker();

            private readonly ServiceProvider _provider;

            public Fixture(string? dbName = null)
            {
                dbName ??= Guid.NewGuid().ToString();
                var services = new ServiceCollection();
                services.AddLogging();
                services.AddDbContext<TrackerContext>(o => o.UseInMemoryDatabase(dbName));
                services.AddScoped<ISignalJournal, SignalJournal>();
                _provider = services.BuildServiceProvider();

                DbContextFactory = new TestDbContextFactory(dbName);
                ExchangeState = new FakeExchangeState();

                var configuration = new ConfigurationBuilder().Build();

                Service = new SignalReconciliationService(
                    NullLogger<SignalReconciliationService>.Instance,
                    configuration,
                    DbContextFactory,
                    new FakeChildTradingClientFactory(ExchangeState),
                    _provider.GetRequiredService<IServiceScopeFactory>(),
                    HeartbeatTracker);
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public void Dispose() => _provider.Dispose();
        }

        private static async Task<(int GroupId, int LinkId, int ChildApiKeyId, int TradeId)> SeedGroupLinkAndTradeAsync(
            TrackerContext db, decimal? tpPrice = null, decimal? slPrice = null, bool linkEnabled = true, bool requiresManualSync = false,
            string symbol = "BTCUSDT", SharedOrderSide side = SharedOrderSide.Buy)
        {
            var user = new User { Email = "user@test.com", Password = "x" };
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var source = new SignalSource { UserId = user.Id, SourceType = SignalSourceType.Manual, Label = "S1", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow };
            db.SignalSources.Add(source);
            var child = new UserApiKey { UserId = user.Id, Name = "Child", Exchange = "Bybit", Key = "ck", Secret = "cs" };
            db.UserApiKeys.Add(child);
            await db.SaveChangesAsync();

            var group = new SignalGroup { UserId = user.Id, Name = "G", Status = SignalGroupStatus.Active, SignalSourceId = source.Id, CreatedAt = DateTime.UtcNow };
            db.SignalGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new SignalLink
            {
                SignalGroupId = group.Id,
                ChildApiKeyId = child.Id,
                Enabled = linkEnabled,
                SizingMode = SignalLinkSizingMode.FixedNotional,
                SizingValue = 1000m,
                RequiresManualSync = requiresManualSync
            };
            db.SignalLinks.Add(link);
            await db.SaveChangesAsync();

            var position = new SignalPosition { SignalGroupId = group.Id, OpenSourceRef = "open-1", Symbol = symbol, Side = SharedPositionSide.Long, Status = SignalPositionStatus.Open, OpenedAt = DateTime.UtcNow };
            db.SignalPositions.Add(position);
            await db.SaveChangesAsync();

            var trade = new SignalTrade
            {
                SignalLinkId = link.Id,
                SignalPositionId = position.Id,
                Symbol = symbol,
                BaseAsset = symbol[..^4],
                QuoteAsset = "USDT",
                Side = side,
                ChildQty = 1m,
                ChildEntryPrice = 100m,
                TpPrice = tpPrice,
                SlPrice = slPrice,
                Status = SignalTradeStatus.Copied,
                CreatedAt = DateTime.UtcNow
            };
            db.SignalTrades.Add(trade);
            await db.SaveChangesAsync();

            return (group.Id, link.Id, child.Id, trade.Id);
        }

        private static SharedPosition Position(string baseAsset, string quoteAsset, decimal size, SharedPositionSide side, decimal? tpPrice = null, decimal? slPrice = null)
            => new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset), $"{baseAsset}{quoteAsset}", size, DateTime.UtcNow)
            { PositionSide = side, TakeProfitPrice = tpPrice, StopLossPrice = slPrice };

        [Test]
        public async Task SweepAllAsync_ChildPositionGone_MarksTradeClosedAsBookkeeping_LeavesChildQtyAndRealizedPnlUntouched()
        {
            using var fixture = new Fixture();
            int groupId, tradeId;
            using (var db = fixture.CreateDbContext())
                (groupId, _, _, tradeId) = await SeedGroupLinkAndTradeAsync(db);
            // No matching Child position seeded at all - the Fake state's position list for this account stays empty.

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.SignalTrades.SingleAsync(x => x.Id == tradeId);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Closed));
            Assert.That(trade.ClosedAt, Is.Not.Null);
            Assert.That(trade.ChildQty, Is.EqualTo(1m), "bookkeeping-close must not zero out the last known ChildQty");
            Assert.That(trade.RealizedPnl, Is.Null, "bookkeeping-close must not invent a RealizedPnl");

            var journal = await verifyDb.SignalJournalEntries.SingleAsync(x => x.SignalGroupId == groupId);
            Assert.That(journal.EventType, Is.EqualTo(SignalJournalEventType.BookkeepingClosed));
            Assert.That(journal.Level, Is.EqualTo(SignalJournalLevel.Info));
            Assert.That(journal.SignalTradeId, Is.EqualTo(tradeId));

            Assert.That(fixture.ExchangeState.Orders, Is.Empty, "must never place an order");
        }

        [Test]
        public async Task SweepAllAsync_TpDiverged_SetsRequiresManualSync_NeverTouchesTheExchange()
        {
            using var fixture = new Fixture();
            int groupId, linkId, childApiKeyId;
            using (var db = fixture.CreateDbContext())
                (groupId, linkId, childApiKeyId, _) = await SeedGroupLinkAndTradeAsync(db, tpPrice: 110m, slPrice: 90m);

            fixture.ExchangeState.PositionsFor(childApiKeyId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, tpPrice: 120m, slPrice: 90m));

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link = await verifyDb.SignalLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.RequiresManualSync, Is.True);

            var journal = await verifyDb.SignalJournalEntries.SingleAsync(x => x.SignalGroupId == groupId);
            Assert.That(journal.EventType, Is.EqualTo(SignalJournalEventType.SignalReconciliationDiverged));
            Assert.That(journal.Level, Is.EqualTo(SignalJournalLevel.Warning));

            Assert.That(fixture.ExchangeState.Orders, Is.Empty);
            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(0));
            Assert.That(fixture.ExchangeState.CancelPositionTpSlCallCount, Is.EqualTo(0));
        }

        [Test]
        public async Task SweepAllAsync_TpSlMatch_DoesNotSetRequiresManualSyncOrJournal()
        {
            using var fixture = new Fixture();
            int linkId, childApiKeyId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, childApiKeyId, _) = await SeedGroupLinkAndTradeAsync(db, tpPrice: 110m, slPrice: 90m);

            fixture.ExchangeState.PositionsFor(childApiKeyId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, tpPrice: 110m, slPrice: 90m));

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link = await verifyDb.SignalLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.RequiresManualSync, Is.False);
            Assert.That(await verifyDb.SignalJournalEntries.CountAsync(), Is.EqualTo(0));
        }

        [Test]
        public async Task SweepAllAsync_PreviouslyDiverged_RecoversOnNextSweep_ClearsFlagAndJournalsRecovery()
        {
            using var fixture = new Fixture();
            int groupId, linkId, childApiKeyId;
            using (var db = fixture.CreateDbContext())
                (groupId, linkId, childApiKeyId, _) = await SeedGroupLinkAndTradeAsync(db, tpPrice: 110m, slPrice: 90m, requiresManualSync: true);

            fixture.ExchangeState.PositionsFor(childApiKeyId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, tpPrice: 110m, slPrice: 90m));

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var link = await verifyDb.SignalLinks.SingleAsync(x => x.Id == linkId);
            Assert.That(link.RequiresManualSync, Is.False);

            var journal = await verifyDb.SignalJournalEntries.SingleAsync(x => x.SignalGroupId == groupId);
            Assert.That(journal.EventType, Is.EqualTo(SignalJournalEventType.SignalReconciliationRecovered));
            Assert.That(journal.Level, Is.EqualTo(SignalJournalLevel.Info));
        }

        [Test]
        public async Task SweepAllAsync_NoOpenTrades_ClearsStaleRequiresManualSyncFlag()
        {
            using var fixture = new Fixture();
            int linkId, tradeId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, _, tradeId) = await SeedGroupLinkAndTradeAsync(db, requiresManualSync: true);

            using (var db = fixture.CreateDbContext())
            {
                var trade = await db.SignalTrades.SingleAsync(x => x.Id == tradeId);
                trade.Status = SignalTradeStatus.Closed; // already closed via the normal path - nothing open left to check
                await db.SaveChangesAsync();
            }

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.SignalLinks.SingleAsync(x => x.Id == linkId)).RequiresManualSync, Is.False);
        }

        [Test]
        public async Task SweepAllAsync_DisabledLink_SkipsEntirely()
        {
            using var fixture = new Fixture();
            int linkId, childApiKeyId;
            using (var db = fixture.CreateDbContext())
                (_, linkId, childApiKeyId, _) = await SeedGroupLinkAndTradeAsync(db, tpPrice: 110m, linkEnabled: false);
            // No matching Child position - would be a bookkeeping-close candidate if the link were enabled.

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Copied), "a disabled link must not be reconciled at all");
        }

        [Test]
        public async Task ExecuteAsync_RecordsAHeartbeatEachLoopIteration()
        {
            using var fixture = new Fixture();
            using var cts = new CancellationTokenSource();
            var task = fixture.Service.ExecuteAsync(cts.Token);

            await Task.Delay(TimeSpan.FromMilliseconds(200));
            cts.Cancel();
            await task;

            Assert.That(fixture.HeartbeatTracker.GetHeartbeats(), Contains.Key(ServiceHeartbeatNames.SignalReconciliation));
        }
    }
}
