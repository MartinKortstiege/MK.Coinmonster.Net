using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for SignalController.PanicAsync (ST-5 kill-switch): closes exactly the open
    /// SignalTrades of the target group (via the executor, not a direct exchange bypass - see the ST-5
    /// plan's Design-Entscheidung #4), never touches another group, and pauses the group + every link.</summary>
    public class SignalPanicTests
    {
        private static SignalController CreateController(TrackerContext db, FakeExchangeState state, int userId = 1)
        {
            var accountResolver = new AccountResolver(db);
            var journal = new SignalJournal(db);
            var configuration = new ConfigurationBuilder().Build();
            var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
            var clientFactory = new FakeChildTradingClientFactory(state);
            var positionCloseNotifier = new PositionCloseNotifier(db, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance);
            var executor = new SignalTradeExecutor(db, journal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<SignalTradeExecutor>.Instance, positionCloseNotifier);
            var correlationApprovalService = new SignalCorrelationApprovalService(db, journal, new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), NullLogger<SignalCorrelationApprovalService>.Instance);
            var controller = new SignalController(NullLogger<SignalController>.Instance, db, accountResolver, journal, executor, correlationApprovalService, clientFactory, new FakeCopyFeeHistoryClient())
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return controller;
        }

        private static async Task<(int GroupId, int LinkId, int PositionId, int TradeId)> SeedOpenTradeAsync(TrackerContext db, FakeExchangeState state, int userId, string symbol = "BTCUSDT")
        {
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

            state.Rules.Add(new SymbolRules(symbol[..^4], "USDT", true, MinTradeQuantity: 0.001m, MinNotionalValue: 5m, QuantityStep: 0.001m, QuantityDecimals: 3, PriceStep: 0.01m, PriceDecimals: 2));

            var accountResolver = new AccountResolver(db);
            var journal = new SignalJournal(db);
            var configuration = new ConfigurationBuilder().Build();
            var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
            var clientFactory = new FakeChildTradingClientFactory(state);
            var positionCloseNotifier = new PositionCloseNotifier(db, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance);
            var executor = new SignalTradeExecutor(db, journal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<SignalTradeExecutor>.Instance, positionCloseNotifier);

            var position = new SignalPosition { SignalGroupId = group.Id, OpenSourceRef = "open-1", Symbol = symbol, Side = SharedPositionSide.Long, Status = SignalPositionStatus.Open, OpenedAt = DateTime.UtcNow };
            db.SignalPositions.Add(position);
            await db.SaveChangesAsync();

            var signal = new Signal { SignalSourceId = source.Id, SourceRef = "open-1", Action = SignalAction.Open, Symbol = symbol, Side = SharedPositionSide.Long, EntryPrice = 50000m };
            await executor.HandleOpenAsync(link.Id, position.Id, signal, CancellationToken.None);

            var trade = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == link.Id && x.SignalPositionId == position.Id);
            Assert.That(trade.Status, Is.EqualTo(SignalTradeStatus.Copied), "sanity check: the seeded trade must actually be open before the panic test runs");

            return (group.Id, link.Id, position.Id, trade.Id);
        }

        [Test]
        public async Task PanicAsync_ClosesOpenTradesPausesGroupAndLinks_LeavesOtherGroupsUntouched()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var state = new FakeExchangeState { LastPrice = 55000m };

            var (targetGroupId, targetLinkId, targetPositionId, _) = await SeedOpenTradeAsync(db, state, userId: 1, symbol: "BTCUSDT");
            var (otherGroupId, otherLinkId, otherPositionId, _) = await SeedOpenTradeAsync(db, state, userId: 1, symbol: "ETHUSDT");

            var controller = CreateController(db, state);
            var result = await controller.PanicAsync(targetGroupId);

            Assert.That(result.Success, Is.True);

            var targetTrade = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == targetLinkId);
            Assert.That(targetTrade.Status, Is.EqualTo(SignalTradeStatus.Closed));

            var targetPosition = await db.SignalPositions.SingleAsync(x => x.Id == targetPositionId);
            Assert.That(targetPosition.Status, Is.EqualTo(SignalPositionStatus.Closed));

            var targetGroup = await db.SignalGroups.SingleAsync(x => x.Id == targetGroupId);
            Assert.That(targetGroup.Status, Is.EqualTo(SignalGroupStatus.Paused));

            var targetLink = await db.SignalLinks.SingleAsync(x => x.Id == targetLinkId);
            Assert.That(targetLink.Enabled, Is.False);

            // The other group must be completely untouched.
            var otherTrade = await db.SignalTrades.SingleAsync(x => x.SignalLinkId == otherLinkId);
            Assert.That(otherTrade.Status, Is.EqualTo(SignalTradeStatus.Copied));

            var otherPosition = await db.SignalPositions.SingleAsync(x => x.Id == otherPositionId);
            Assert.That(otherPosition.Status, Is.EqualTo(SignalPositionStatus.Open));

            var otherGroup = await db.SignalGroups.SingleAsync(x => x.Id == otherGroupId);
            Assert.That(otherGroup.Status, Is.EqualTo(SignalGroupStatus.Active));

            var otherLink = await db.SignalLinks.SingleAsync(x => x.Id == otherLinkId);
            Assert.That(otherLink.Enabled, Is.True);

            var journal = await db.SignalJournalEntries.SingleAsync(x => x.SignalGroupId == targetGroupId && x.EventType == SignalJournalEventType.PanicTriggered);
            Assert.That(journal.Level, Is.EqualTo(SignalJournalLevel.Warning));
        }

        [Test]
        public async Task PanicAsync_NoOpenTrades_StillPausesGroupAndLinks()
        {
            using var db = InMemoryTrackerContextFactory.Create();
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

            var link = new SignalLink { SignalGroupId = group.Id, ChildApiKeyId = child.Id, Enabled = true, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 1000m };
            db.SignalLinks.Add(link);
            await db.SaveChangesAsync();

            var controller = CreateController(db, new FakeExchangeState(), user.Id);
            var result = await controller.PanicAsync(group.Id);

            Assert.That(result.Success, Is.True);
            Assert.That((await db.SignalGroups.SingleAsync(x => x.Id == group.Id)).Status, Is.EqualTo(SignalGroupStatus.Paused));
            Assert.That((await db.SignalLinks.SingleAsync(x => x.Id == link.Id)).Enabled, Is.False);
        }

        [Test]
        public async Task PanicAsync_UnknownGroup_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db, new FakeExchangeState());

            var result = await controller.PanicAsync(999);

            Assert.That(result.Success, Is.False);
        }
    }
}
