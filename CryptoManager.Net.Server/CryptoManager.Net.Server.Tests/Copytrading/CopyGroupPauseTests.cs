using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class CopyGroupPauseTests
    {
        private static CopyController CreateController(CryptoManager.Net.Database.TrackerContext dbContext, int userId)
        {
            var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
            var accountResolver = new FakeAccountResolver();
            var copyJournal = new CopyJournal(dbContext);
            var clientFactory = new FakeChildTradingClientFactory(new FakeExchangeState());
            var volumeCalculator = new VolumeCalculator(configuration, NullLogger<VolumeCalculator>.Instance);
            var executor = new CopyTradeExecutor(dbContext, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance, new PositionCloseNotifier(dbContext, new NoOpEmailSender(), new NoOpTelegramNotifier(), NullLogger<PositionCloseNotifier>.Instance));
            var controller = new CopyController(
                NullLogger<CopyController>.Instance,
                dbContext,
                accountResolver,
                copyJournal,
                clientFactory,
                new FakeCopyFeeHistoryClient(),
                volumeCalculator,
                new FakeReconciliationTrigger(),
                executor)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext()
                }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return controller;
        }

        private static async Task<CopyGroup> AddGroupAsync(CryptoManager.Net.Database.TrackerContext dbContext, int userId, CopyGroupStatus status)
        {
            var group = new CopyGroup
            {
                UserId = userId,
                Name = "Test Group",
                MasterAccountId = 1,
                Status = status,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            dbContext.CopyGroups.Add(group);
            await dbContext.SaveChangesAsync();
            return group;
        }

        [Test]
        public async Task Pause_ActiveGroup_SetsStatusPausedAndWritesJournalEntry()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var group = await AddGroupAsync(dbContext, 1, CopyGroupStatus.Active);
            var controller = CreateController(dbContext, 1);

            var result = await controller.PauseGroupAsync(group.Id);

            Assert.That(result.Success, Is.True);
            var updated = await dbContext.CopyGroups.SingleAsync(x => x.Id == group.Id);
            Assert.That(updated.Status, Is.EqualTo(CopyGroupStatus.Paused));
            var journalEntries = await dbContext.CopyJournalEntries.Where(x => x.CopyGroupId == group.Id).ToListAsync();
            Assert.That(journalEntries, Has.Count.EqualTo(1));
            Assert.That(journalEntries[0].EventType, Is.EqualTo(CopyJournalEventType.GroupPaused));
        }

        [Test]
        public async Task Pause_AlreadyPausedGroup_NoOpNoDuplicateJournalEntry()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var group = await AddGroupAsync(dbContext, 1, CopyGroupStatus.Paused);
            var controller = CreateController(dbContext, 1);

            var result = await controller.PauseGroupAsync(group.Id);

            Assert.That(result.Success, Is.True);
            var journalEntries = await dbContext.CopyJournalEntries.Where(x => x.CopyGroupId == group.Id).ToListAsync();
            Assert.That(journalEntries, Is.Empty);
        }

        [Test]
        public async Task Resume_PausedGroup_SetsStatusActiveAndWritesJournalEntry()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var group = await AddGroupAsync(dbContext, 1, CopyGroupStatus.Paused);
            var controller = CreateController(dbContext, 1);

            var result = await controller.ResumeGroupAsync(group.Id);

            Assert.That(result.Success, Is.True);
            var updated = await dbContext.CopyGroups.SingleAsync(x => x.Id == group.Id);
            Assert.That(updated.Status, Is.EqualTo(CopyGroupStatus.Active));
            var journalEntries = await dbContext.CopyJournalEntries.Where(x => x.CopyGroupId == group.Id).ToListAsync();
            Assert.That(journalEntries, Has.Count.EqualTo(1));
            Assert.That(journalEntries[0].EventType, Is.EqualTo(CopyJournalEventType.GroupResumed));
        }

        [Test]
        public async Task Resume_AlreadyActiveGroup_NoOp()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var group = await AddGroupAsync(dbContext, 1, CopyGroupStatus.Active);
            var controller = CreateController(dbContext, 1);

            var result = await controller.ResumeGroupAsync(group.Id);

            Assert.That(result.Success, Is.True);
            var journalEntries = await dbContext.CopyJournalEntries.Where(x => x.CopyGroupId == group.Id).ToListAsync();
            Assert.That(journalEntries, Is.Empty);
        }

        [Test]
        public async Task Pause_GroupNotOwnedByUser_ReturnsNotFound()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var group = await AddGroupAsync(dbContext, 1, CopyGroupStatus.Active);
            var controller = CreateController(dbContext, 2); // different user

            var result = await controller.PauseGroupAsync(group.Id);

            Assert.That(result.Success, Is.False);
        }
    }
}
