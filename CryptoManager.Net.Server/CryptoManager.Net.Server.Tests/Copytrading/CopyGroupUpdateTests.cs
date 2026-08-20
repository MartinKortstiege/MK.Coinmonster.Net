using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    /// <summary>Coverage for CopyController.UpdateGroupAsync - previously untested (see the Telegram-Themen
    /// feature's own research), picked up as a side effect of adding CopyGroup.TelegramTopicId to the
    /// request/persisted-entity round trip.</summary>
    public class CopyGroupUpdateTests
    {
        private static CopyController CreateController(TrackerContext dbContext, int userId)
        {
            var configuration = new ConfigurationBuilder().Build();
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
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return controller;
        }

        private static async Task<CopyGroup> AddGroupAsync(TrackerContext dbContext, int userId, int masterAccountId = 1)
        {
            var group = new CopyGroup
            {
                UserId = userId,
                Name = "Test Group",
                MasterAccountId = masterAccountId,
                Status = CopyGroupStatus.Active,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            dbContext.CopyGroups.Add(group);
            await dbContext.SaveChangesAsync();
            return group;
        }

        [Test]
        public async Task UpdateGroupAsync_ValidRequest_UpdatesNameAndTelegramTopicId()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await AddGroupAsync(db, userId: 1);
            var controller = CreateController(db, userId: 1);

            var result = await controller.UpdateGroupAsync(group.Id, new UpdateCopyGroupRequest
            {
                Name = "Renamed",
                MasterAccountId = group.MasterAccountId,
                TelegramTopicId = "42"
            });

            Assert.That(result.Success, Is.True);
            var updated = await db.CopyGroups.SingleAsync(x => x.Id == group.Id);
            Assert.That(updated.Name, Is.EqualTo("Renamed"));
            Assert.That(updated.TelegramTopicId, Is.EqualTo("42"));
        }

        [Test]
        public async Task UpdateGroupAsync_BlankTelegramTopicId_ClearsToNull()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await AddGroupAsync(db, userId: 1);
            group.TelegramTopicId = "42";
            await db.SaveChangesAsync();
            var controller = CreateController(db, userId: 1);

            var result = await controller.UpdateGroupAsync(group.Id, new UpdateCopyGroupRequest
            {
                Name = group.Name,
                MasterAccountId = group.MasterAccountId,
                TelegramTopicId = "  "
            });

            Assert.That(result.Success, Is.True);
            var updated = await db.CopyGroups.SingleAsync(x => x.Id == group.Id);
            Assert.That(updated.TelegramTopicId, Is.Null);
        }

        [Test]
        public async Task UpdateGroupAsync_NonNumericTelegramTopicId_ReturnsErrorAndDoesNotSave()
        {
            // Regression for a confirmed live data bug: a CopyGroup.TelegramTopicId column had ended up
            // holding the group's own Name (a free-text field with no format guard before this) instead of a
            // numeric message_thread_id - TelegramNotifier's long.TryParse then silently dropped topic
            // routing and every Close notification landed in the chat's default/General location instead.
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await AddGroupAsync(db, userId: 1);
            var controller = CreateController(db, userId: 1);

            var result = await controller.UpdateGroupAsync(group.Id, new UpdateCopyGroupRequest
            {
                Name = group.Name,
                MasterAccountId = group.MasterAccountId,
                TelegramTopicId = group.Name // exactly the confirmed-live mistake - the group's own name, not a numeric id
            });

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.Single().Code, Is.EqualTo(ApiErrors.TelegramTopicIdMustBeNumeric.Code));
            var updated = await db.CopyGroups.SingleAsync(x => x.Id == group.Id);
            Assert.That(updated.TelegramTopicId, Is.Null, "the invalid value must never reach the database");
        }

        [Test]
        public async Task UpdateGroupAsync_GroupNotFound_ReturnsError()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var controller = CreateController(db, userId: 1);

            var result = await controller.UpdateGroupAsync(999, new UpdateCopyGroupRequest { Name = "X", MasterAccountId = 1 });

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task UpdateGroupAsync_OtherUsersGroup_ReturnsError()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var group = await AddGroupAsync(db, userId: 2);
            var controller = CreateController(db, userId: 1);

            var result = await controller.UpdateGroupAsync(group.Id, new UpdateCopyGroupRequest { Name = "X", MasterAccountId = group.MasterAccountId });

            Assert.That(result.Success, Is.False);
        }
    }
}
