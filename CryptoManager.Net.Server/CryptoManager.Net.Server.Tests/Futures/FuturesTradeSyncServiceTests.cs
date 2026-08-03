using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Futures;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Futures
{
    public class FuturesTradeSyncServiceTests
    {
        private static FuturesTradeSyncService CreateService(TrackerContext db, FakeExchangeState state)
            => new FuturesTradeSyncService(db, new FakeChildTradingClientFactory(state), NullLogger<FuturesTradeSyncService>.Instance);

        private static async Task<UserApiKey> SeedAccountAsync(TrackerContext db, int userId = 1)
        {
            var account = new UserApiKey { UserId = userId, Name = "MyAccount", Exchange = "Bybit", Key = "k", Secret = "s" };
            db.UserApiKeys.Add(account);
            await db.SaveChangesAsync();
            return account;
        }

        private static ClosedPnlEntry Entry(string orderId, string symbol, decimal pnl, DateTime closeTime)
            => new ClosedPnlEntry(orderId, symbol, SharedOrderSide.Buy, 1m, 100m, 110m, pnl, 0.1m, 0.1m, closeTime.AddMinutes(-30), closeTime);

        [Test]
        public async Task SyncAsync_FirstSyncNoPriorRows_PersistsFetchedTrades()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var state = new FakeExchangeState();
            state.ClosedPnlByAccountId[account.Id] = new List<ClosedPnlEntry> { Entry("o1", "BTCUSDT", 10m, DateTime.UtcNow) };

            var service = CreateService(db, state);
            await service.SyncAsync(account, TradingMode.PerpetualLinear, CancellationToken.None);

            var rows = await db.FuturesTrades.Where(x => x.UserApiKeyId == account.Id).ToListAsync();
            Assert.That(rows, Has.Count.EqualTo(1));
            Assert.That(rows[0].ExchangeOrderId, Is.EqualTo("o1"));
            Assert.That(rows[0].RealizedPnl, Is.EqualTo(10m));
        }

        [Test]
        public async Task SyncAsync_FirstSyncNoPriorRows_LoopsInSevenDayWindowsCoveringTheNinetyDayLookback()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var state = new FakeExchangeState();
            // Present-but-empty (not absent) - an absent key means "call failed" in this fake, which would
            // make SyncAsync bail out after the first window instead of looping through all of them.
            state.ClosedPnlByAccountId[account.Id] = new List<ClosedPnlEntry>();

            var service = CreateService(db, state);
            await service.SyncAsync(account, TradingMode.PerpetualLinear, CancellationToken.None);

            // Bybit's closed-pnl endpoint caps the queryable interval at 7 days and ignores a lone startTime
            // with no endTime (confirmed live) - a 90-day lookback must be split into ceil(90/7) = 13 calls,
            // never one wide-open call.
            Assert.That(state.ClosedPnlStartTimeCallLog, Has.Count.EqualTo(13));
            var firstRequestedStart = state.ClosedPnlStartTimeCallLog[0]!.Value;
            Assert.That(firstRequestedStart, Is.GreaterThan(DateTime.UtcNow.AddDays(-91)).And.LessThan(DateTime.UtcNow.AddDays(-89)));
        }

        [Test]
        public async Task SyncAsync_SecondCall_ResumesFromPersistedWatermarkNotFromScratch()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var state = new FakeExchangeState();
            var firstCloseTime = DateTime.UtcNow.AddDays(-5);
            state.ClosedPnlByAccountId[account.Id] = new List<ClosedPnlEntry> { Entry("o1", "BTCUSDT", 10m, firstCloseTime) };

            var service = CreateService(db, state);
            await service.SyncAsync(account, TradingMode.PerpetualLinear, CancellationToken.None);
            state.ClosedPnlStartTimeCallLog.Clear();

            await service.SyncAsync(account, TradingMode.PerpetualLinear, CancellationToken.None);

            // The watermark (5 days ago) to now fits in a single <=7-day window - one call, not another
            // full 13-window sweep from the original 90-day lookback.
            Assert.That(state.ClosedPnlStartTimeCallLog, Has.Count.EqualTo(1));
            Assert.That(state.ClosedPnlStartTimeCallLog[0], Is.EqualTo(firstCloseTime), "second sync must resume from the persisted MAX(CloseTime), not the original lookback");
        }

        [Test]
        public async Task SyncAsync_ReFetchingTheBoundaryTrade_DoesNotDuplicateIt()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var state = new FakeExchangeState();
            var closeTime = DateTime.UtcNow.AddDays(-1);
            // Same entry returned on every call, as a real "startTime is inclusive" exchange API would.
            state.ClosedPnlByAccountId[account.Id] = new List<ClosedPnlEntry> { Entry("o1", "BTCUSDT", 10m, closeTime) };

            var service = CreateService(db, state);
            await service.SyncAsync(account, TradingMode.PerpetualLinear, CancellationToken.None);
            await service.SyncAsync(account, TradingMode.PerpetualLinear, CancellationToken.None);
            await service.SyncAsync(account, TradingMode.PerpetualLinear, CancellationToken.None);

            var rows = await db.FuturesTrades.Where(x => x.UserApiKeyId == account.Id).ToListAsync();
            Assert.That(rows, Has.Count.EqualTo(1), "dedup on (UserApiKeyId, ExchangeOrderId) must prevent the repeatedly-refetched boundary row from duplicating");
        }

        [Test]
        public async Task SyncAsync_ExchangeCallFails_FallsBackWithoutThrowingAndKeepsExistingData()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var account = await SeedAccountAsync(db);
            var state = new FakeExchangeState();
            // No ClosedPnlByAccountId entry seeded at all -> GetClosedPnlAsync returns (null, null), simulating a failed call.

            db.FuturesTrades.Add(new FuturesTrade { UserApiKeyId = account.Id, ExchangeOrderId = "existing", Symbol = "BTCUSDT", RealizedPnl = 5m, OpenTime = DateTime.UtcNow.AddDays(-2), CloseTime = DateTime.UtcNow.AddDays(-1) });
            await db.SaveChangesAsync();

            var service = CreateService(db, state);
            Assert.DoesNotThrowAsync(async () => await service.SyncAsync(account, TradingMode.PerpetualLinear, CancellationToken.None));

            var rows = await db.FuturesTrades.Where(x => x.UserApiKeyId == account.Id).ToListAsync();
            Assert.That(rows, Has.Count.EqualTo(1), "already-persisted data must survive a failed sync attempt untouched");
        }
    }
}
