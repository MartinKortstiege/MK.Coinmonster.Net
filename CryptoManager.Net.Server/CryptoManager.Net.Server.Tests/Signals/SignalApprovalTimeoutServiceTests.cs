using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for SignalApprovalTimeoutService (ST-5): expires a still-Pending SignalPendingApproval
    /// once its ExpiresAt has passed, mirroring the terminal shape an explicit human Reject produces
    /// (SignalTradeExecutorTests.RejectPendingApprovalAsync_... covers that path directly).</summary>
    public class SignalApprovalTimeoutServiceTests
    {
        private sealed class Fixture : IDisposable
        {
            public SignalApprovalTimeoutService Service { get; }
            public TestDbContextFactory DbContextFactory { get; }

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
                var configuration = new ConfigurationBuilder().Build();

                Service = new SignalApprovalTimeoutService(
                    NullLogger<SignalApprovalTimeoutService>.Instance,
                    configuration,
                    DbContextFactory,
                    _provider.GetRequiredService<IServiceScopeFactory>());
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public void Dispose() => _provider.Dispose();
        }

        private static async Task<(int GroupId, int TradeId, int PendingApprovalId)> SeedPendingApprovalAsync(TrackerContext db, DateTime expiresAt)
        {
            var user = new User { Email = "u@test.com", Password = "x", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow };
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

            var link = new SignalLink { SignalGroupId = group.Id, ChildApiKeyId = child.Id, Enabled = true, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 1000m, ApprovalRequired = true };
            db.SignalLinks.Add(link);
            await db.SaveChangesAsync();

            var position = new SignalPosition { SignalGroupId = group.Id, OpenSourceRef = "open-1", Symbol = "BTCUSDT", Side = SharedPositionSide.Long, Status = SignalPositionStatus.Open, OpenedAt = DateTime.UtcNow };
            db.SignalPositions.Add(position);
            await db.SaveChangesAsync();

            var trade = new SignalTrade { SignalLinkId = link.Id, SignalPositionId = position.Id, Symbol = "BTCUSDT", BaseAsset = "BTC", QuoteAsset = "USDT", Side = SharedOrderSide.Buy, Status = SignalTradeStatus.PendingApproval, CreatedAt = DateTime.UtcNow };
            db.SignalTrades.Add(trade);
            await db.SaveChangesAsync();

            var pending = new SignalPendingApproval { SignalTradeId = trade.Id, SignalJson = "{}", Answer = SignalPendingApprovalAnswer.Pending, CreatedAt = DateTime.UtcNow, ExpiresAt = expiresAt };
            db.SignalPendingApprovals.Add(pending);
            await db.SaveChangesAsync();

            return (group.Id, trade.Id, pending.Id);
        }

        [Test]
        public async Task SweepAllAsync_ExpiredPending_MarksTradeRejectedAndPendingExpired()
        {
            using var fixture = new Fixture();
            int groupId, tradeId, pendingId;
            using (var db = fixture.CreateDbContext())
                (groupId, tradeId, pendingId) = await SeedPendingApprovalAsync(db, DateTime.UtcNow.AddMinutes(-1));

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var trade = await verifyDb.SignalTrades.SingleAsync(x => x.Id == tradeId);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Rejected));
            Assert.That(trade.RejectReasonCode, Is.EqualTo(nameof(SignalRejectReasonCode.ApprovalExpired)));

            var pending = await verifyDb.SignalPendingApprovals.SingleAsync(x => x.Id == pendingId);
            Assert.That(pending.Answer, Is.EqualTo(SignalPendingApprovalAnswer.Expired));
            Assert.That(pending.AnsweredAt, Is.Not.Null);

            var journal = await verifyDb.SignalJournalEntries.SingleAsync(x => x.SignalGroupId == groupId && x.EventType == SignalJournalEventType.ApprovalExpired);
            Assert.That(journal.Level, Is.EqualTo(SignalJournalLevel.Warning));
        }

        [Test]
        public async Task SweepAllAsync_NotYetExpired_LeavesPendingUntouched()
        {
            using var fixture = new Fixture();
            int tradeId, pendingId;
            using (var db = fixture.CreateDbContext())
                (_, tradeId, pendingId) = await SeedPendingApprovalAsync(db, DateTime.UtcNow.AddMinutes(15));

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.SignalTrades.SingleAsync(x => x.Id == tradeId)).Status, Is.EqualTo(SignalTradeStatus.PendingApproval));
            Assert.That((await verifyDb.SignalPendingApprovals.SingleAsync(x => x.Id == pendingId)).Answer, Is.EqualTo(SignalPendingApprovalAnswer.Pending));
        }

        [Test]
        public async Task SweepAllAsync_AlreadyAnswered_NeverRevisited()
        {
            using var fixture = new Fixture();
            int pendingId;
            using (var db = fixture.CreateDbContext())
            {
                int tradeId;
                (_, tradeId, pendingId) = await SeedPendingApprovalAsync(db, DateTime.UtcNow.AddMinutes(-1));
                var pending = await db.SignalPendingApprovals.SingleAsync(x => x.Id == pendingId);
                pending.Answer = SignalPendingApprovalAnswer.Approved;
                var trade = await db.SignalTrades.SingleAsync(x => x.Id == tradeId);
                trade.Status = SignalTradeStatus.Copied;
                await db.SaveChangesAsync();
            }

            await fixture.Service.SweepAllAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.SignalPendingApprovals.SingleAsync(x => x.Id == pendingId)).Answer, Is.EqualTo(SignalPendingApprovalAnswer.Approved), "must never touch an already-answered pending, even if its ExpiresAt is in the past");
        }

        // TG-4: SweepAllCorrelationApprovalsAsync - the ambiguous-correlation analogue of the sweep above.

        private static async Task<(int GroupId, int PendingId)> SeedPendingCorrelationApprovalAsync(TrackerContext db, DateTime expiresAt)
        {
            var user = new User { Email = "u@test.com", Password = "x", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow };
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var source = new SignalSource { UserId = user.Id, SourceType = SignalSourceType.Manual, Label = "S1", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow };
            db.SignalSources.Add(source);
            await db.SaveChangesAsync();

            var group = new SignalGroup { UserId = user.Id, Name = "G", Status = SignalGroupStatus.Active, SignalSourceId = source.Id, CreatedAt = DateTime.UtcNow };
            db.SignalGroups.Add(group);
            await db.SaveChangesAsync();

            var pending = new SignalCorrelationPendingApproval
            {
                SignalGroupId = group.Id,
                SignalJson = "{}",
                CandidatePositionIdsJson = "[]",
                Answer = SignalCorrelationPendingApprovalAnswer.Pending,
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = expiresAt
            };
            db.SignalCorrelationPendingApprovals.Add(pending);
            await db.SaveChangesAsync();

            return (group.Id, pending.Id);
        }

        [Test]
        public async Task SweepAllCorrelationApprovalsAsync_ExpiredPending_MarksExpiredAndJournals()
        {
            using var fixture = new Fixture();
            int groupId, pendingId;
            using (var db = fixture.CreateDbContext())
                (groupId, pendingId) = await SeedPendingCorrelationApprovalAsync(db, DateTime.UtcNow.AddMinutes(-1));

            await fixture.Service.SweepAllCorrelationApprovalsAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            var pending = await verifyDb.SignalCorrelationPendingApprovals.SingleAsync(x => x.Id == pendingId);
            Assert.That(pending.Answer, Is.EqualTo(SignalCorrelationPendingApprovalAnswer.Expired));
            Assert.That(pending.AnsweredAt, Is.Not.Null);

            var journal = await verifyDb.SignalJournalEntries.SingleAsync(x => x.SignalGroupId == groupId && x.EventType == SignalJournalEventType.CorrelationApprovalExpired);
            Assert.That(journal.Level, Is.EqualTo(SignalJournalLevel.Warning));
        }

        [Test]
        public async Task SweepAllCorrelationApprovalsAsync_NotYetExpired_LeavesPendingUntouched()
        {
            using var fixture = new Fixture();
            int pendingId;
            using (var db = fixture.CreateDbContext())
                (_, pendingId) = await SeedPendingCorrelationApprovalAsync(db, DateTime.UtcNow.AddMinutes(15));

            await fixture.Service.SweepAllCorrelationApprovalsAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.SignalCorrelationPendingApprovals.SingleAsync(x => x.Id == pendingId)).Answer, Is.EqualTo(SignalCorrelationPendingApprovalAnswer.Pending));
        }

        [Test]
        public async Task SweepAllCorrelationApprovalsAsync_AlreadyAnswered_NeverRevisited()
        {
            using var fixture = new Fixture();
            int pendingId;
            using (var db = fixture.CreateDbContext())
            {
                (_, pendingId) = await SeedPendingCorrelationApprovalAsync(db, DateTime.UtcNow.AddMinutes(-1));
                var pending = await db.SignalCorrelationPendingApprovals.SingleAsync(x => x.Id == pendingId);
                pending.Answer = SignalCorrelationPendingApprovalAnswer.Resolved;
                await db.SaveChangesAsync();
            }

            await fixture.Service.SweepAllCorrelationApprovalsAsync(CancellationToken.None);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.SignalCorrelationPendingApprovals.SingleAsync(x => x.Id == pendingId)).Answer, Is.EqualTo(SignalCorrelationPendingApprovalAnswer.Resolved), "must never touch an already-answered pending, even if its ExpiresAt is in the past");
        }
    }
}
