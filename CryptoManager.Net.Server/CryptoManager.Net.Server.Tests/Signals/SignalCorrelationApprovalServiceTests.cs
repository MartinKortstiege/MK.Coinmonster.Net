using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Email;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Text.Json;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for SignalCorrelationApprovalService (TG-4): resolving/rejecting an ambiguous-
    /// correlation candidate pick, against a real SignalTradeExecutor/FakeExchangeState pipeline (same
    /// fixture-building approach as SignalPanicTests/SignalEngineServiceTests) so a Resolve genuinely closes
    /// a real position, not just flips a status flag. Every DB access - seeding, the service's own
    /// TrackerContext, the per-link scope it creates for SignalTradeExecutor, and every test assertion - uses
    /// its own freshly-created TrackerContext against one shared named in-memory database (TestDbContextFactory),
    /// same "always re-query, never reuse a stale tracked instance" discipline SignalEngineServiceTests
    /// already established (EF's identity map would otherwise silently hand back a stale tracked entity).</summary>
    public class SignalCorrelationApprovalServiceTests
    {
        private sealed class Fixture : IDisposable
        {
            public TestDbContextFactory DbContextFactory { get; }
            public FakeExchangeState ExchangeState { get; } = new() { LastPrice = 55000m };
            public SignalCorrelationApprovalService Service { get; }

            private readonly ServiceProvider _provider;

            public Fixture()
            {
                var dbName = Guid.NewGuid().ToString();
                DbContextFactory = new TestDbContextFactory(dbName);

                var services = new ServiceCollection();
                services.AddLogging();
                services.AddDbContext<TrackerContext>(o => o.UseInMemoryDatabase(dbName));
                services.AddScoped<ISignalJournal, SignalJournal>();
                services.AddScoped<IAccountResolver, AccountResolver>();
                services.AddSingleton<VolumeCalculator>();
                services.AddSingleton<IEmailSender, NoOpEmailSender>();
                services.AddSingleton<ITelegramNotifier, NoOpTelegramNotifier>();
                services.AddScoped<PositionCloseNotifier>();
                services.AddScoped<SignalTradeExecutor>();
                services.AddSingleton<IChildTradingClientFactory>(new FakeChildTradingClientFactory(ExchangeState));
                services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
                _provider = services.BuildServiceProvider();

                var serviceDb = DbContextFactory.CreateDbContext();
                Service = new SignalCorrelationApprovalService(serviceDb, new SignalJournal(serviceDb), _provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<SignalCorrelationApprovalService>.Instance);
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public void Dispose() => _provider.Dispose();
        }

        /// <summary>Seeds two independently-Opened SignalPositions (same symbol+side, one link) - exactly the
        /// shape SignalCorrelator.Correlate would call Ambiguous on - each with a real Copied SignalTrade, via
        /// a real SignalTradeExecutor.HandleOpenAsync call (mirrors SignalPanicTests.SeedOpenTradeAsync).</summary>
        private static async Task<(int GroupId, int LinkId, int Position1Id, int Position2Id)> SeedTwoOpenPositionsAsync(Fixture fixture, int userId = 1, string symbol = "BTCUSDT")
        {
            using var db = fixture.CreateDbContext();

            var source = new SignalSource { UserId = userId, SourceType = SignalSourceType.Manual, Label = $"S-{Guid.NewGuid()}", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow };
            db.SignalSources.Add(source);
            var child = new UserApiKey { UserId = userId, Name = "Child", Exchange = "Bybit", Key = Guid.NewGuid().ToString(), Secret = "cs" };
            db.UserApiKeys.Add(child);
            await db.SaveChangesAsync();

            var group = new SignalGroup { UserId = userId, Name = $"G-{Guid.NewGuid()}", Status = SignalGroupStatus.Active, SignalSourceId = source.Id, CreatedAt = DateTime.UtcNow };
            db.SignalGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new SignalLink { SignalGroupId = group.Id, ChildApiKeyId = child.Id, Enabled = true, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 1000m };
            db.SignalLinks.Add(link);
            await db.SaveChangesAsync();

            fixture.ExchangeState.Rules.Add(new SymbolRules(symbol[..^4], "USDT", true, MinTradeQuantity: 0.001m, MinNotionalValue: 5m, QuantityStep: 0.001m, QuantityDecimals: 3, PriceStep: 0.01m, PriceDecimals: 2));

            var accountResolver = new AccountResolver(db);
            var journal = new SignalJournal(db);
            var configuration = new ConfigurationBuilder().Build();
            var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
            var clientFactory = new FakeChildTradingClientFactory(fixture.ExchangeState);
            var positionCloseNotifier = new PositionCloseNotifier(db, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance);
            var executor = new SignalTradeExecutor(db, journal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<SignalTradeExecutor>.Instance, positionCloseNotifier);

            var position1 = new SignalPosition { SignalGroupId = group.Id, OpenSourceRef = "open-1", Symbol = symbol, Side = SharedPositionSide.Long, Status = SignalPositionStatus.Open, OpenedAt = DateTime.UtcNow };
            var position2 = new SignalPosition { SignalGroupId = group.Id, OpenSourceRef = "open-2", Symbol = symbol, Side = SharedPositionSide.Long, Status = SignalPositionStatus.Open, OpenedAt = DateTime.UtcNow.AddMinutes(1) };
            db.SignalPositions.AddRange(position1, position2);
            await db.SaveChangesAsync();

            await executor.HandleOpenAsync(link.Id, position1.Id, new Signal { SignalSourceId = source.Id, SourceRef = "open-1", Action = SignalAction.Open, Symbol = symbol, Side = SharedPositionSide.Long, EntryPrice = 50000m }, CancellationToken.None);
            await executor.HandleOpenAsync(link.Id, position2.Id, new Signal { SignalSourceId = source.Id, SourceRef = "open-2", Action = SignalAction.Open, Symbol = symbol, Side = SharedPositionSide.Long, EntryPrice = 50000m }, CancellationToken.None);

            Assert.That(await db.SignalTrades.CountAsync(x => x.SignalLinkId == link.Id && x.Status == SignalTradeStatus.Copied), Is.EqualTo(2), "sanity check: both seeded trades must actually be open before the resolve/reject test runs");

            return (group.Id, link.Id, position1.Id, position2.Id);
        }

        private static async Task<int> SeedPendingApprovalAsync(Fixture fixture, int groupId, int position1Id, int position2Id, SignalAction action = SignalAction.Close, DateTime? expiresAt = null)
        {
            using var db = fixture.CreateDbContext();
            var pending = new SignalCorrelationPendingApproval
            {
                SignalGroupId = groupId,
                SignalJson = JsonSerializer.Serialize(new Signal { SignalSourceId = 1, SourceRef = "close-1", Action = action, Symbol = "BTCUSDT", Side = SharedPositionSide.Long }),
                CandidatePositionIdsJson = JsonSerializer.Serialize(new[] { position1Id, position2Id }),
                Answer = SignalCorrelationPendingApprovalAnswer.Pending,
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = expiresAt ?? DateTime.UtcNow.AddMinutes(15)
            };
            db.SignalCorrelationPendingApprovals.Add(pending);
            await db.SaveChangesAsync();
            return pending.Id;
        }

        [Test]
        public async Task ResolveAsync_ValidCandidate_ClosesThatPositionAndTrade_LeavesTheOtherUntouched()
        {
            using var fixture = new Fixture();
            var (groupId, linkId, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture);
            var pendingId = await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            var result = await fixture.Service.ResolveAsync(pendingId, position1Id, CancellationToken.None);

            Assert.That(result, Is.EqualTo(CorrelationApprovalActionResult.Success));

            using var verifyDb = fixture.CreateDbContext();
            var position1 = await verifyDb.SignalPositions.SingleAsync(x => x.Id == position1Id);
            Assert.That(position1.Status, Is.EqualTo(SignalPositionStatus.Closed));
            var position2 = await verifyDb.SignalPositions.SingleAsync(x => x.Id == position2Id);
            Assert.That(position2.Status, Is.EqualTo(SignalPositionStatus.Open), "only the selected candidate is acted on");

            var trade1 = await verifyDb.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == position1Id);
            Assert.That(trade1.Status, Is.EqualTo(SignalTradeStatus.Closed));
            var trade2 = await verifyDb.SignalTrades.SingleAsync(x => x.SignalLinkId == linkId && x.SignalPositionId == position2Id);
            Assert.That(trade2.Status, Is.EqualTo(SignalTradeStatus.Copied));

            var pending = await verifyDb.SignalCorrelationPendingApprovals.SingleAsync(x => x.Id == pendingId);
            Assert.That(pending.Answer, Is.EqualTo(SignalCorrelationPendingApprovalAnswer.Resolved));
            Assert.That(pending.SelectedSignalPositionId, Is.EqualTo(position1Id));
            Assert.That(pending.AnsweredAt, Is.Not.Null);

            Assert.That(await verifyDb.SignalJournalEntries.CountAsync(x => x.SignalGroupId == groupId && x.EventType == SignalJournalEventType.CorrelationApprovalResolved), Is.EqualTo(1));
        }

        [Test]
        public async Task ResolveAsync_CandidateNotInStoredList_ReturnsInvalidCandidate()
        {
            using var fixture = new Fixture();
            var (groupId, _, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture);
            var pendingId = await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            var result = await fixture.Service.ResolveAsync(pendingId, selectedSignalPositionId: 999999, CancellationToken.None);

            Assert.That(result, Is.EqualTo(CorrelationApprovalActionResult.InvalidCandidate));
            using var verifyDb = fixture.CreateDbContext();
            var pending = await verifyDb.SignalCorrelationPendingApprovals.SingleAsync(x => x.Id == pendingId);
            Assert.That(pending.Answer, Is.EqualTo(SignalCorrelationPendingApprovalAnswer.Pending), "an invalid pick must never consume the approval");
        }

        [Test]
        public async Task ResolveAsync_CandidatePositionAlreadyClosedMeanwhile_ReturnsInvalidCandidate()
        {
            using var fixture = new Fixture();
            var (groupId, _, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture);
            var pendingId = await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            using (var db = fixture.CreateDbContext())
            {
                var position1 = await db.SignalPositions.SingleAsync(x => x.Id == position1Id);
                position1.Status = SignalPositionStatus.Closed;
                position1.ClosedAt = DateTime.UtcNow;
                await db.SaveChangesAsync();
            }

            var result = await fixture.Service.ResolveAsync(pendingId, position1Id, CancellationToken.None);

            Assert.That(result, Is.EqualTo(CorrelationApprovalActionResult.InvalidCandidate));
        }

        [Test]
        public async Task ResolveAsync_AlreadyAnswered_ReturnsAlreadyAnswered()
        {
            using var fixture = new Fixture();
            var (groupId, _, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture);
            var pendingId = await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            var first = await fixture.Service.ResolveAsync(pendingId, position1Id, CancellationToken.None);
            var second = await fixture.Service.ResolveAsync(pendingId, position2Id, CancellationToken.None);

            Assert.That(first, Is.EqualTo(CorrelationApprovalActionResult.Success));
            Assert.That(second, Is.EqualTo(CorrelationApprovalActionResult.AlreadyAnswered));
            using var verifyDb = fixture.CreateDbContext();
            var position2 = await verifyDb.SignalPositions.SingleAsync(x => x.Id == position2Id);
            Assert.That(position2.Status, Is.EqualTo(SignalPositionStatus.Open), "the second (already-answered) call must never act on anything");
        }

        [Test]
        public async Task ResolveAsync_UnknownId_ReturnsNotFound()
        {
            using var fixture = new Fixture();

            var result = await fixture.Service.ResolveAsync(999999, 1, CancellationToken.None);

            Assert.That(result, Is.EqualTo(CorrelationApprovalActionResult.NotFound));
        }

        [Test]
        public async Task RejectAsync_MarksRejectedAndNeverTouchesAnyPosition()
        {
            using var fixture = new Fixture();
            var (groupId, _, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture);
            var pendingId = await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            var result = await fixture.Service.RejectAsync(pendingId, CancellationToken.None);

            Assert.That(result, Is.EqualTo(CorrelationApprovalActionResult.Success));
            using var verifyDb = fixture.CreateDbContext();
            var pending = await verifyDb.SignalCorrelationPendingApprovals.SingleAsync(x => x.Id == pendingId);
            Assert.That(pending.Answer, Is.EqualTo(SignalCorrelationPendingApprovalAnswer.Rejected));
            Assert.That(await verifyDb.SignalPositions.CountAsync(x => x.Status == SignalPositionStatus.Open), Is.EqualTo(2), "a reject never touches either candidate");
            Assert.That(await verifyDb.SignalJournalEntries.CountAsync(x => x.SignalGroupId == groupId && x.EventType == SignalJournalEventType.CorrelationApprovalRejected), Is.EqualTo(1));
        }

        [Test]
        public async Task RejectAsync_AlreadyAnswered_ReturnsAlreadyAnswered()
        {
            using var fixture = new Fixture();
            var (groupId, _, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture);
            var pendingId = await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            await fixture.Service.RejectAsync(pendingId, CancellationToken.None);
            var second = await fixture.Service.RejectAsync(pendingId, CancellationToken.None);

            Assert.That(second, Is.EqualTo(CorrelationApprovalActionResult.AlreadyAnswered));
        }
    }
}
