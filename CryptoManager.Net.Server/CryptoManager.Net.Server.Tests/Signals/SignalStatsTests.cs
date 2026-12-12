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
    /// <summary>Coverage for SignalController.GetStatsAsync (ST-6/ST-7 acceptance criteria #4): correlation
    /// hit-rate, average slippage, and reject-reason breakdown, all computed from existing
    /// SignalJournalEntry/SignalTrade rows.</summary>
    public class SignalStatsTests
    {
        private static SignalController CreateController(TrackerContext db, int userId = 1)
        {
            var accountResolver = new AccountResolver(db);
            var journal = new SignalJournal(db);
            var configuration = new ConfigurationBuilder().Build();
            var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
            var clientFactory = new FakeChildTradingClientFactory(new FakeExchangeState());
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

        private static async Task<(int GroupId, int LinkId)> SeedGroupAndLinkAsync(TrackerContext db, int userId = 1)
        {
            // No User row is created here (same posture as SignalPanicTests.SeedOpenTradeAsync) - the
            // controller's UserId scoping only compares against SignalGroup.UserId, and none of these tests
            // exercise a code path that Includes the User navigation.
            var source = new SignalSource { UserId = userId, SourceType = SignalSourceType.Manual, Label = "S1", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow };
            db.SignalSources.Add(source);
            var child = new UserApiKey { UserId = userId, Name = "Child", Exchange = "Bybit", Key = Guid.NewGuid().ToString(), Secret = "cs" };
            db.UserApiKeys.Add(child);
            await db.SaveChangesAsync();

            var group = new SignalGroup { UserId = userId, Name = "G", Status = SignalGroupStatus.Active, SignalSourceId = source.Id, CreatedAt = DateTime.UtcNow };
            db.SignalGroups.Add(group);
            await db.SaveChangesAsync();

            var link = new SignalLink { SignalGroupId = group.Id, ChildApiKeyId = child.Id, Enabled = true, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 1000m };
            db.SignalLinks.Add(link);
            await db.SaveChangesAsync();

            return (group.Id, link.Id);
        }

        private static async Task SeedJournalAsync(TrackerContext db, int userId, int groupId, params SignalJournalEventType[] eventTypes)
        {
            var journal = new SignalJournal(db);
            foreach (var eventType in eventTypes)
                await journal.LogAsync(userId, null, groupId, SignalJournalLevel.Info, eventType, before: null, after: null);
        }

        private static async Task<int> SeedTradeAsync(TrackerContext db, int groupId, int linkId, SignalTradeStatus status, decimal? slippagePct = null, string? rejectReasonCode = null, string symbol = "BTCUSDT")
        {
            var position = new SignalPosition { SignalGroupId = groupId, OpenSourceRef = $"open-{Guid.NewGuid()}", Symbol = symbol, Side = SharedPositionSide.Long, Status = SignalPositionStatus.Open, OpenedAt = DateTime.UtcNow };
            db.SignalPositions.Add(position);
            await db.SaveChangesAsync();

            var trade = new SignalTrade
            {
                SignalLinkId = linkId,
                SignalPositionId = position.Id,
                Symbol = symbol,
                BaseAsset = symbol[..^4],
                QuoteAsset = "USDT",
                Side = SharedOrderSide.Buy,
                Status = status,
                SlippagePct = slippagePct,
                RejectReasonCode = rejectReasonCode,
                CreatedAt = DateTime.UtcNow
            };
            db.SignalTrades.Add(trade);
            await db.SaveChangesAsync();
            return trade.Id;
        }

        [Test]
        public async Task GetStatsAsync_CorrelationEvents_ComputesHitRate()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (groupId, _) = await SeedGroupAndLinkAsync(db);
            await SeedJournalAsync(db, 1, groupId,
                SignalJournalEventType.PositionOpened, SignalJournalEventType.PositionOpened,
                SignalJournalEventType.PositionMatched,
                SignalJournalEventType.CorrelationAmbiguous,
                SignalJournalEventType.CorrelationNoMatch);

            var controller = CreateController(db);
            var result = await controller.GetStatsAsync(groupId);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.CorrelationTotalCount, Is.EqualTo(5));
            Assert.That(result.Data!.CorrelationHitRatePct, Is.EqualTo(60m).Within(0.01m), "3 of 5 (2 Opened + 1 Matched) hit");
        }

        [Test]
        public async Task GetStatsAsync_NoCorrelationEventsYet_ReturnsNullHitRate()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (groupId, _) = await SeedGroupAndLinkAsync(db);

            var controller = CreateController(db);
            var result = await controller.GetStatsAsync(groupId);

            Assert.That(result.Data!.CorrelationHitRatePct, Is.Null);
            Assert.That(result.Data!.CorrelationTotalCount, Is.EqualTo(0));
        }

        [Test]
        public async Task GetStatsAsync_UnrelatedJournalEventTypes_ExcludedFromCorrelationCount()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (groupId, _) = await SeedGroupAndLinkAsync(db);
            await SeedJournalAsync(db, 1, groupId, SignalJournalEventType.PositionOpened, SignalJournalEventType.TradeOpened, SignalJournalEventType.Error);

            var controller = CreateController(db);
            var result = await controller.GetStatsAsync(groupId);

            Assert.That(result.Data!.CorrelationTotalCount, Is.EqualTo(1));
            Assert.That(result.Data!.CorrelationHitRatePct, Is.EqualTo(100m));
        }

        [Test]
        public async Task GetStatsAsync_AverageSlippage_OnlyAveragesTradesWithAKnownValue()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (groupId, linkId) = await SeedGroupAndLinkAsync(db);
            await SeedTradeAsync(db, groupId, linkId, SignalTradeStatus.Closed, slippagePct: 1m);
            await SeedTradeAsync(db, groupId, linkId, SignalTradeStatus.Closed, slippagePct: 3m);
            await SeedTradeAsync(db, groupId, linkId, SignalTradeStatus.Copied, slippagePct: null); // no SignalPriceEntry - excluded

            var controller = CreateController(db);
            var result = await controller.GetStatsAsync(groupId);

            Assert.That(result.Data!.AvgSlippagePct, Is.EqualTo(2m));
        }

        [Test]
        public async Task GetStatsAsync_RejectReasonBreakdown_RatesAgainstTotalOpenAttempts()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (groupId, linkId) = await SeedGroupAndLinkAsync(db);
            await SeedTradeAsync(db, groupId, linkId, SignalTradeStatus.Copied);
            await SeedTradeAsync(db, groupId, linkId, SignalTradeStatus.Rejected, rejectReasonCode: "DailyLimit");
            await SeedTradeAsync(db, groupId, linkId, SignalTradeStatus.Rejected, rejectReasonCode: "DailyLimit");
            await SeedTradeAsync(db, groupId, linkId, SignalTradeStatus.Rejected, rejectReasonCode: "MaxSlExceeded");

            var controller = CreateController(db);
            var result = await controller.GetStatsAsync(groupId);

            Assert.That(result.Data!.TotalOpenAttempts, Is.EqualTo(4));
            var breakdown = result.Data!.RejectReasonBreakdown.ToList();
            Assert.That(breakdown, Has.Count.EqualTo(2));
            var dailyLimit = breakdown.Single(x => x.ReasonCode == "DailyLimit");
            Assert.That(dailyLimit.Count, Is.EqualTo(2));
            Assert.That(dailyLimit.RatePct, Is.EqualTo(50m));
        }

        [Test]
        public async Task GetStatsAsync_SignalLinkIdFilter_ScopesSlippageAndRejectsButNotCorrelation()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (groupId, link1) = await SeedGroupAndLinkAsync(db);
            var child2 = new UserApiKey { UserId = 1, Name = "Child2", Exchange = "Bybit", Key = Guid.NewGuid().ToString(), Secret = "cs" };
            db.UserApiKeys.Add(child2);
            await db.SaveChangesAsync();
            var link2 = new SignalLink { SignalGroupId = groupId, ChildApiKeyId = child2.Id, Enabled = true, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 1000m };
            db.SignalLinks.Add(link2);
            await db.SaveChangesAsync();

            await SeedTradeAsync(db, groupId, link1, SignalTradeStatus.Closed, slippagePct: 5m);
            await SeedTradeAsync(db, groupId, link2.Id, SignalTradeStatus.Closed, slippagePct: 1m);
            await SeedJournalAsync(db, 1, groupId, SignalJournalEventType.PositionOpened);

            var controller = CreateController(db);
            var result = await controller.GetStatsAsync(groupId, signalLinkId: link1);

            Assert.That(result.Data!.AvgSlippagePct, Is.EqualTo(5m), "must only average link1's own trade");
            Assert.That(result.Data!.TotalOpenAttempts, Is.EqualTo(1));
            Assert.That(result.Data!.CorrelationTotalCount, Is.EqualTo(1), "correlation stays group-wide regardless of the link filter");
        }

        [Test]
        public async Task GetStatsAsync_UnknownGroup_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var result = await controller.GetStatsAsync(999);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task GetStatsAsync_LinkFromAnotherGroup_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (groupId, _) = await SeedGroupAndLinkAsync(db);
            var (_, otherLinkId) = await SeedGroupAndLinkAsync(db);

            var controller = CreateController(db);
            var result = await controller.GetStatsAsync(groupId, signalLinkId: otherLinkId);

            Assert.That(result.Success, Is.False);
        }
    }
}
