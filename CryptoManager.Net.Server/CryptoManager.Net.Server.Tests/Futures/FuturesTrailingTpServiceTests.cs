using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Futures;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Services;
using CryptoManager.Net.Copytrading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Futures
{
    public class FuturesTrailingTpServiceTests
    {
        private sealed class Fixture : IDisposable
        {
            public FuturesTrailingTpService Service { get; }
            public FakeExchangeState ExchangeState { get; }
            public TestDbContextFactory DbContextFactory { get; }

            public Fixture(int? intervalSeconds = null)
            {
                var dbName = Guid.NewGuid().ToString();
                DbContextFactory = new TestDbContextFactory(dbName);
                ExchangeState = new FakeExchangeState();

                var configValues = new Dictionary<string, string?>();
                if (intervalSeconds != null)
                    configValues["Futures:TrailingTpIntervalSeconds"] = intervalSeconds.Value.ToString();
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(configValues).Build();

                Service = new FuturesTrailingTpService(
                    NullLogger<FuturesTrailingTpService>.Instance,
                    configuration,
                    DbContextFactory,
                    new FakeChildTradingClientFactory(ExchangeState),
                    new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance),
                    new ServiceHeartbeatTracker());
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public void Dispose() { }
        }

        private static async Task<int> SeedAccountAsync(TrackerContext db, string name = "Account")
        {
            if (!await db.Users.AnyAsync(x => x.Id == 1))
            {
                db.Users.Add(new User { Id = 1, Email = "test@test.com" });
                await db.SaveChangesAsync();
            }

            var account = new UserApiKey { UserId = 1, Name = name, Exchange = "Bybit", Key = "k", Secret = "s" };
            db.UserApiKeys.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        }

        private static async Task SeedActiveCopyChildAsync(TrackerContext db, int childAccountId)
        {
            var master = new UserApiKey { UserId = 1, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            db.UserApiKeys.Add(master);
            await db.SaveChangesAsync();

            var group = new CopyGroup { UserId = 1, Name = "G", MasterAccountId = master.Id, MasterTradingMode = TradingMode.PerpetualLinear, Status = CopyGroupStatus.Active, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            db.CopyGroups.Add(group);
            await db.SaveChangesAsync();

            db.CopyLinks.Add(new CopyLink { CopyGroupId = group.Id, ChildAccountId = childAccountId, Factor = 1m, Enabled = true, OutOfSyncRecoveryMode = CopyLinkRecoveryMode.Manual });
            await db.SaveChangesAsync();
        }

        private static FuturesTrailingTp TrailingConfig(int accountId, string symbol, SharedPositionSide side, decimal activationPrice, decimal distance, decimal? watermark = null)
            => new FuturesTrailingTp { UserApiKeyId = accountId, Symbol = symbol, PositionSide = side, ActivationPrice = activationPrice, TrailingDistance = distance, HighWatermark = watermark, CreatedAt = DateTime.UtcNow };

        private static SharedPosition Position(string baseAsset, string quoteAsset, decimal size, SharedPositionSide side, decimal? averageOpenPrice = null, decimal? tp = null)
            => new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset), $"{baseAsset}{quoteAsset}", size, DateTime.UtcNow) { PositionSide = side, AverageOpenPrice = averageOpenPrice, TakeProfitPrice = tp };

        [Test]
        public async Task SweepAsync_NotYetActivated_LeavesTpAndWatermarkUntouched()
        {
            using var fixture = new Fixture();
            int accountId;
            using (var db = fixture.CreateDbContext())
            {
                accountId = await SeedAccountAsync(db);
                // Long, activates at 120 - price hasn't reached it yet.
                db.FuturesTrailingTps.Add(TrailingConfig(accountId, "BTCUSDT", SharedPositionSide.Long, activationPrice: 120m, distance: 6m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(accountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));
            fixture.ExchangeState.LastPrice = 110m; // favorable, but not past the activation price yet

            await fixture.Service.SweepAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(accountId).Single().TakeProfitPrice, Is.Null);
            using var verifyDb = fixture.CreateDbContext();
            var config = await verifyDb.FuturesTrailingTps.SingleAsync(x => x.UserApiKeyId == accountId);
            Assert.That(config.HighWatermark, Is.Null);
        }

        [Test]
        public async Task SweepAsync_ActivationReached_SeedsWatermarkAndSetsTp()
        {
            using var fixture = new Fixture();
            int accountId;
            using (var db = fixture.CreateDbContext())
            {
                accountId = await SeedAccountAsync(db);
                db.FuturesTrailingTps.Add(TrailingConfig(accountId, "BTCUSDT", SharedPositionSide.Long, activationPrice: 120m, distance: 6m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(accountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));
            fixture.ExchangeState.LastPrice = 120m; // exactly reaches activation

            await fixture.Service.SweepAsync(CancellationToken.None);

            // watermark = 120; TP = 120 - 6 = 114
            Assert.That(fixture.ExchangeState.PositionsFor(accountId).Single().TakeProfitPrice, Is.EqualTo(114m));
            using var verifyDb = fixture.CreateDbContext();
            var config = await verifyDb.FuturesTrailingTps.SingleAsync(x => x.UserApiKeyId == accountId);
            Assert.That(config.HighWatermark, Is.EqualTo(120m));
        }

        [Test]
        public async Task SweepAsync_ShortActivationReached_SeedsWatermarkAndSetsTp()
        {
            using var fixture = new Fixture();
            int accountId;
            using (var db = fixture.CreateDbContext())
            {
                accountId = await SeedAccountAsync(db);
                db.FuturesTrailingTps.Add(TrailingConfig(accountId, "BTCUSDT", SharedPositionSide.Short, activationPrice: 80m, distance: 4m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(accountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Short, averageOpenPrice: 100m));
            fixture.ExchangeState.LastPrice = 80m;

            await fixture.Service.SweepAsync(CancellationToken.None);

            // watermark = 80; TP = 80 + 4 = 84
            Assert.That(fixture.ExchangeState.PositionsFor(accountId).Single().TakeProfitPrice, Is.EqualTo(84m));
            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.FuturesTrailingTps.SingleAsync(x => x.UserApiKeyId == accountId)).HighWatermark, Is.EqualTo(80m));
        }

        [Test]
        public async Task SweepAsync_PullbackAfterActivation_DoesNotLoosenTp()
        {
            using var fixture = new Fixture();
            int accountId;
            using (var db = fixture.CreateDbContext())
            {
                accountId = await SeedAccountAsync(db);
                db.FuturesTrailingTps.Add(TrailingConfig(accountId, "BTCUSDT", SharedPositionSide.Long, activationPrice: 120m, distance: 6.5m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(accountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));

            fixture.ExchangeState.LastPrice = 130m; // activates and trails up to 130
            await fixture.Service.SweepAsync(CancellationToken.None);
            // watermark = 130; TP = 130 - 6.5 = 123.5
            Assert.That(fixture.ExchangeState.PositionsFor(accountId).Single().TakeProfitPrice, Is.EqualTo(123.5m));

            fixture.ExchangeState.LastPrice = 125m; // pulled back - watermark and TP must not loosen
            await fixture.Service.SweepAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(accountId).Single().TakeProfitPrice, Is.EqualTo(123.5m));
            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.FuturesTrailingTps.SingleAsync(x => x.UserApiKeyId == accountId)).HighWatermark, Is.EqualTo(130m));
        }

        [Test]
        public async Task SweepAsync_PositionClosedSinceConfigured_RemovesConfigRow()
        {
            using var fixture = new Fixture();
            int accountId;
            using (var db = fixture.CreateDbContext())
            {
                accountId = await SeedAccountAsync(db);
                db.FuturesTrailingTps.Add(TrailingConfig(accountId, "BTCUSDT", SharedPositionSide.Long, activationPrice: 120m, distance: 6m));
                await db.SaveChangesAsync();
            }
            // No matching open position seeded - it has since closed (whether via this TP or manually).

            await fixture.Service.SweepAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That(await verifyDb.FuturesTrailingTps.AnyAsync(x => x.UserApiKeyId == accountId), Is.False);
        }

        [Test]
        public async Task SweepAsync_LivePriceUnavailable_SkipsThisSweep()
        {
            using var fixture = new Fixture();
            int accountId;
            using (var db = fixture.CreateDbContext())
            {
                accountId = await SeedAccountAsync(db);
                db.FuturesTrailingTps.Add(TrailingConfig(accountId, "BTCUSDT", SharedPositionSide.Long, activationPrice: 120m, distance: 6m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(accountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));
            // ExchangeState.LastPrice left at its default null - live price unreadable this sweep

            await fixture.Service.SweepAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(accountId).Single().TakeProfitPrice, Is.Null);
            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.FuturesTrailingTps.SingleAsync(x => x.UserApiKeyId == accountId)).HighWatermark, Is.Null);
        }

        [Test]
        public async Task SweepAsync_AccountIsActiveCopytradingChild_NeverTouchesItsTp()
        {
            // The central safety-net test: PositionReconciliationService already manages TP/SL for any
            // account that's an active Copytrading ChildAccount - this sweep must skip such accounts
            // entirely, or the two services would fight over the same TP every sweep.
            using var fixture = new Fixture();
            int accountId;
            using (var db = fixture.CreateDbContext())
            {
                accountId = await SeedAccountAsync(db, "Child");
                await SeedActiveCopyChildAsync(db, accountId);
                db.FuturesTrailingTps.Add(TrailingConfig(accountId, "BTCUSDT", SharedPositionSide.Long, activationPrice: 120m, distance: 6m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(accountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));
            fixture.ExchangeState.LastPrice = 130m; // would activate and trail if it were applied

            await fixture.Service.SweepAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(accountId).Single().TakeProfitPrice, Is.Null);
            using var verifyDb = fixture.CreateDbContext();
            var config = await verifyDb.FuturesTrailingTps.SingleAsync(x => x.UserApiKeyId == accountId);
            Assert.That(config.HighWatermark, Is.Null, "must not even activate - the account is entirely skipped");
        }

        [Test]
        public async Task SweepAsync_AccountIsDisabledCopyChild_StillAppliesTrailingTp()
        {
            using var fixture = new Fixture();
            int accountId;
            using (var db = fixture.CreateDbContext())
            {
                accountId = await SeedAccountAsync(db, "Child");
                await SeedActiveCopyChildAsync(db, accountId);
                (await db.CopyLinks.SingleAsync(x => x.ChildAccountId == accountId)).Enabled = false;
                db.FuturesTrailingTps.Add(TrailingConfig(accountId, "BTCUSDT", SharedPositionSide.Long, activationPrice: 120m, distance: 6m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.PositionsFor(accountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));
            fixture.ExchangeState.LastPrice = 120m;

            await fixture.Service.SweepAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(accountId).Single().TakeProfitPrice, Is.EqualTo(114m));
        }

        [Test]
        public async Task SweepAsync_AccountSupportsNativeTrailingStop_SkipsEntirely()
        {
            // Bybit sets/manages its own native trailing stop directly at write time (FuturesController.
            // SetTrailingTpAsync) - this app-side polling emulation must never also touch the plain TP price
            // for such an account, or the two would fight every sweep. A leftover FuturesTrailingTp row can
            // still exist for a native account (kept purely as an "activation price we remembered" cache -
            // see FuturesController.SetTrailingTpAsync's own doc comment), so this must be an unconditional
            // early skip, not something that only applies when there's nothing to do.
            using var fixture = new Fixture();
            int accountId;
            using (var db = fixture.CreateDbContext())
            {
                accountId = await SeedAccountAsync(db);
                db.FuturesTrailingTps.Add(TrailingConfig(accountId, "BTCUSDT", SharedPositionSide.Long, activationPrice: 120m, distance: 6m));
                await db.SaveChangesAsync();
            }

            fixture.ExchangeState.SupportsNativeTrailingStop = true;
            fixture.ExchangeState.PositionsFor(accountId).Add(Position("BTC", "USDT", 1m, SharedPositionSide.Long, averageOpenPrice: 100m));
            fixture.ExchangeState.LastPrice = 130m; // would activate and trail if the emulation applied

            await fixture.Service.SweepAsync(CancellationToken.None);

            Assert.That(fixture.ExchangeState.PositionsFor(accountId).Single().TakeProfitPrice, Is.Null);
            Assert.That(fixture.ExchangeState.SetPositionTpSlCallCount, Is.EqualTo(0));
            using var verifyDb = fixture.CreateDbContext();
            var config = await verifyDb.FuturesTrailingTps.SingleAsync(x => x.UserApiKeyId == accountId);
            Assert.That(config.HighWatermark, Is.Null, "must not even seed a watermark - the account is entirely skipped");
        }

        [Test]
        public async Task SweepAsync_NoConfigsAtAll_DoesNothing()
        {
            using var fixture = new Fixture();
            await fixture.Service.SweepAsync(CancellationToken.None); // must not throw with an empty table
            Assert.Pass();
        }
    }
}
