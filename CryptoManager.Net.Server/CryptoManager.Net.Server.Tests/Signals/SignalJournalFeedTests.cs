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
    /// <summary>Coverage for SignalController.GetJournalAsync (ST-6 Signal-Feed): the new symbol filter
    /// (text match against MessageJson, same technique as CopyController.MatchesPosition) and paging - the
    /// endpoint's groupId/from/to/eventType/level filters already existed and are covered elsewhere.</summary>
    public class SignalJournalFeedTests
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

        private static async Task<int> SeedGroupAsync(TrackerContext db, int userId = 1)
        {
            var user = new User { Id = userId, Email = $"u{userId}@test.com", Password = "x", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow };
            db.Users.Add(user);
            var source = new SignalSource { UserId = userId, SourceType = SignalSourceType.Manual, Label = "S1", Enabled = true, ConfigJson = "{}", CreatedAt = DateTime.UtcNow };
            db.SignalSources.Add(source);
            await db.SaveChangesAsync();

            var group = new SignalGroup { UserId = userId, Name = "G", Status = SignalGroupStatus.Active, SignalSourceId = source.Id, CreatedAt = DateTime.UtcNow };
            db.SignalGroups.Add(group);
            await db.SaveChangesAsync();
            return group.Id;
        }

        private static async Task LogAsync(TrackerContext db, int userId, int groupId, string symbol, SignalJournalEventType eventType = SignalJournalEventType.Received, DateTime? timestamp = null)
        {
            var journal = new SignalJournal(db);
            await journal.LogAsync(userId, null, groupId, SignalJournalLevel.Info, eventType, before: null, after: new { Symbol = symbol });
            if (timestamp != null)
            {
                var entry = await db.SignalJournalEntries.OrderByDescending(x => x.Id).FirstAsync();
                entry.Timestamp = timestamp.Value;
                await db.SaveChangesAsync();
            }
        }

        [Test]
        public async Task GetJournalAsync_SymbolFilter_OnlyReturnsMatchingEntries()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var groupId = await SeedGroupAsync(db);
            await LogAsync(db, 1, groupId, "BTCUSDT");
            await LogAsync(db, 1, groupId, "ETHUSDT");

            var controller = CreateController(db);
            var result = await controller.GetJournalAsync(groupId: groupId, symbol: "BTCUSDT");

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Count(), Is.EqualTo(1));
            Assert.That(result.Data!.Single().MessageJson, Does.Contain("BTCUSDT"));
        }

        [Test]
        public async Task GetJournalAsync_SymbolFilter_CaseAndSubstringInsensitive_StillMatches()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var groupId = await SeedGroupAsync(db);
            await LogAsync(db, 1, groupId, "BTCUSDT");

            var controller = CreateController(db);
            var result = await controller.GetJournalAsync(groupId: groupId, symbol: "BTC");

            Assert.That(result.Data!.Count(), Is.EqualTo(1));
        }

        [Test]
        public async Task GetJournalAsync_NoSymbolFilter_ReturnsEverything()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var groupId = await SeedGroupAsync(db);
            await LogAsync(db, 1, groupId, "BTCUSDT");
            await LogAsync(db, 1, groupId, "ETHUSDT");

            var controller = CreateController(db);
            var result = await controller.GetJournalAsync(groupId: groupId);

            Assert.That(result.Data!.Count(), Is.EqualTo(2));
        }

        [Test]
        public async Task GetJournalAsync_Paging_OrdersDescendingByTimestampAndRespectsPageSize()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var groupId = await SeedGroupAsync(db);
            var now = DateTime.UtcNow;
            await LogAsync(db, 1, groupId, "OLDEST", timestamp: now.AddMinutes(-10));
            await LogAsync(db, 1, groupId, "MIDDLE", timestamp: now.AddMinutes(-5));
            await LogAsync(db, 1, groupId, "NEWEST", timestamp: now);

            var controller = CreateController(db);
            var page1 = await controller.GetJournalAsync(groupId: groupId, page: 1, pageSize: 2);

            Assert.That(page1.Data!.Count(), Is.EqualTo(2));
            Assert.That(page1.Data!.First().MessageJson, Does.Contain("NEWEST"));
            Assert.That(page1.Total, Is.EqualTo(3));

            var page2 = await controller.GetJournalAsync(groupId: groupId, page: 2, pageSize: 2);
            Assert.That(page2.Data!.Count(), Is.EqualTo(1));
            Assert.That(page2.Data!.Single().MessageJson, Does.Contain("OLDEST"));
        }

        [Test]
        public async Task GetJournalAsync_OtherUsersEntries_NeverReturned()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var group1 = await SeedGroupAsync(db, userId: 1);
            var group2 = await SeedGroupAsync(db, userId: 2);
            await LogAsync(db, 1, group1, "BTCUSDT");
            await LogAsync(db, 2, group2, "BTCUSDT");

            var controller = CreateController(db, userId: 1);
            var result = await controller.GetJournalAsync();

            Assert.That(result.Data!.Count(), Is.EqualTo(1));
        }
    }
}
