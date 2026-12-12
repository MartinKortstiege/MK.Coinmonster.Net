using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Email;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Text.Json;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for SignalController's TG-4 correlation-approval endpoints (list/resolve/reject) -
    /// wires a real SignalCorrelationApprovalService (not a throwaway one) so Resolve genuinely closes a
    /// position through SignalTradeExecutor, same DI-fixture approach as
    /// SignalCorrelationApprovalServiceTests.</summary>
    public class SignalCorrelationApprovalControllerTests
    {
        private sealed class Fixture : IDisposable
        {
            public TestDbContextFactory DbContextFactory { get; }
            public FakeExchangeState ExchangeState { get; } = new() { LastPrice = 55000m };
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
            }

            public TrackerContext CreateDbContext() => DbContextFactory.CreateDbContext();

            public SignalController CreateController(int userId = 1)
            {
                var db = CreateDbContext();
                var accountResolver = new AccountResolver(db);
                var journal = new SignalJournal(db);
                var configuration = new ConfigurationBuilder().Build();
                var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
                var clientFactory = new FakeChildTradingClientFactory(ExchangeState);
                var positionCloseNotifier = new PositionCloseNotifier(db, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance);
                var executor = new SignalTradeExecutor(db, journal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<SignalTradeExecutor>.Instance, positionCloseNotifier);
                var correlationApprovalService = new SignalCorrelationApprovalService(db, journal, _provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<SignalCorrelationApprovalService>.Instance);

                var controller = new SignalController(NullLogger<SignalController>.Instance, db, accountResolver, journal, executor, correlationApprovalService, clientFactory, new FakeCopyFeeHistoryClient())
                {
                    ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
                };
                controller.ControllerContext.HttpContext.Items["userId"] = userId;
                return controller;
            }

            public void Dispose() => _provider.Dispose();
        }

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

            return (group.Id, link.Id, position1.Id, position2.Id);
        }

        private static async Task<int> SeedPendingApprovalAsync(Fixture fixture, int groupId, int position1Id, int position2Id)
        {
            using var db = fixture.CreateDbContext();
            var pending = new SignalCorrelationPendingApproval
            {
                SignalGroupId = groupId,
                SignalJson = JsonSerializer.Serialize(new Signal { SignalSourceId = 1, SourceRef = "close-1", Action = SignalAction.Close, Symbol = "BTCUSDT", Side = SharedPositionSide.Long }),
                CandidatePositionIdsJson = JsonSerializer.Serialize(new[] { position1Id, position2Id }),
                Answer = SignalCorrelationPendingApprovalAnswer.Pending,
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddMinutes(15)
            };
            db.SignalCorrelationPendingApprovals.Add(pending);
            await db.SaveChangesAsync();
            return pending.Id;
        }

        [Test]
        public async Task ListCorrelationApprovalsAsync_ReturnsCandidatesWithFullDetails()
        {
            using var fixture = new Fixture();
            var (groupId, _, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture);
            await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            var controller = fixture.CreateController();
            var result = await controller.ListCorrelationApprovalsAsync(groupId);

            Assert.That(result.Success, Is.True);
            var approval = result.Data!.Single();
            Assert.That(approval.Action, Is.EqualTo("Close"));
            Assert.That(approval.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(approval.Candidates, Has.Count.EqualTo(2));
            Assert.That(approval.Candidates.Select(x => x.SignalPositionId), Is.EquivalentTo(new[] { position1Id, position2Id }));
        }

        [Test]
        public async Task ListCorrelationApprovalsAsync_OtherUsersGroup_ReturnsError()
        {
            using var fixture = new Fixture();
            var (groupId, _, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture, userId: 2);
            await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            var controller = fixture.CreateController(userId: 1);
            var result = await controller.ListCorrelationApprovalsAsync(groupId);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task ResolveCorrelationApprovalAsync_ValidCandidate_ClosesPositionAndReturnsOk()
        {
            using var fixture = new Fixture();
            var (groupId, linkId, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture);
            var pendingId = await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            var controller = fixture.CreateController();
            var result = await controller.ResolveCorrelationApprovalAsync(groupId, pendingId, new ResolveSignalCorrelationApprovalRequest { SelectedSignalPositionId = position1Id });

            Assert.That(result.Success, Is.True);

            using var verifyDb = fixture.CreateDbContext();
            Assert.That((await verifyDb.SignalPositions.SingleAsync(x => x.Id == position1Id)).Status, Is.EqualTo(SignalPositionStatus.Closed));
            Assert.That((await verifyDb.SignalPositions.SingleAsync(x => x.Id == position2Id)).Status, Is.EqualTo(SignalPositionStatus.Open));
        }

        [Test]
        public async Task ResolveCorrelationApprovalAsync_InvalidCandidate_ReturnsError()
        {
            using var fixture = new Fixture();
            var (groupId, _, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture);
            var pendingId = await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            var controller = fixture.CreateController();
            var result = await controller.ResolveCorrelationApprovalAsync(groupId, pendingId, new ResolveSignalCorrelationApprovalRequest { SelectedSignalPositionId = 999999 });

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task ResolveCorrelationApprovalAsync_NotOwnedByUser_ReturnsError()
        {
            using var fixture = new Fixture();
            var (groupId, _, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture, userId: 2);
            var pendingId = await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            var controller = fixture.CreateController(userId: 1);
            var result = await controller.ResolveCorrelationApprovalAsync(groupId, pendingId, new ResolveSignalCorrelationApprovalRequest { SelectedSignalPositionId = position1Id });

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task RejectCorrelationApprovalAsync_MarksRejectedAndReturnsOk()
        {
            using var fixture = new Fixture();
            var (groupId, _, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture);
            var pendingId = await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            var controller = fixture.CreateController();
            var result = await controller.RejectCorrelationApprovalAsync(groupId, pendingId);

            Assert.That(result.Success, Is.True);
            using var verifyDb = fixture.CreateDbContext();
            var pending = await verifyDb.SignalCorrelationPendingApprovals.SingleAsync(x => x.Id == pendingId);
            Assert.That(pending.Answer, Is.EqualTo(SignalCorrelationPendingApprovalAnswer.Rejected));
        }

        [Test]
        public async Task RejectCorrelationApprovalAsync_AlreadyAnswered_ReturnsError()
        {
            using var fixture = new Fixture();
            var (groupId, _, position1Id, position2Id) = await SeedTwoOpenPositionsAsync(fixture);
            var pendingId = await SeedPendingApprovalAsync(fixture, groupId, position1Id, position2Id);

            var controller = fixture.CreateController();
            await controller.RejectCorrelationApprovalAsync(groupId, pendingId);
            var second = await controller.RejectCorrelationApprovalAsync(groupId, pendingId);

            Assert.That(second.Success, Is.False);
        }
    }
}
