using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class CopyGroupSyncStatusTests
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
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return controller;
        }

        private static async Task<CopyGroup> AddGroupAsync(CryptoManager.Net.Database.TrackerContext dbContext, int userId, CopyGroupStatus status, params (bool RequiresManualSync, CopyLinkRecoveryMode Mode, bool Enabled)[] links)
        {
            var master = new CryptoManager.Net.Database.Models.UserApiKey { UserId = userId, Name = "Master", Exchange = "Bybit", Key = "mk", Secret = "ms" };
            dbContext.UserApiKeys.Add(master);
            await dbContext.SaveChangesAsync();

            var group = new CopyGroup
            {
                UserId = userId,
                Name = "Test Group",
                MasterAccountId = master.Id,
                Status = status,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            dbContext.CopyGroups.Add(group);
            await dbContext.SaveChangesAsync();

            var childAccountId = 2;
            foreach (var (requiresManualSync, mode, enabled) in links)
            {
                dbContext.CopyLinks.Add(new CopyLink
                {
                    CopyGroupId = group.Id,
                    ChildAccountId = childAccountId++,
                    Factor = 1.0m,
                    Enabled = enabled,
                    RequiresManualSync = requiresManualSync,
                    OutOfSyncRecoveryMode = mode
                });
            }
            await dbContext.SaveChangesAsync();
            return group;
        }

        private static async Task<CopyGroupSyncStatus> GetSyncStatusAsync(CryptoManager.Net.Database.TrackerContext dbContext, int userId)
        {
            var controller = CreateController(dbContext, userId);
            var result = await controller.ListGroupsAsync();
            Assert.That(result.Success, Is.True);
            return result.Data!.Single().SyncStatus;
        }

        [Test]
        public async Task PausedGroup_AlwaysPaused_RegardlessOfLinkState()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            await AddGroupAsync(db, 1, CopyGroupStatus.Paused, (true, CopyLinkRecoveryMode.Automatic, true));

            Assert.That(await GetSyncStatusAsync(db, 1), Is.EqualTo(CopyGroupSyncStatus.Paused));
        }

        [Test]
        public async Task NoLinks_InSyncManual()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            await AddGroupAsync(db, 1, CopyGroupStatus.Active);

            Assert.That(await GetSyncStatusAsync(db, 1), Is.EqualTo(CopyGroupSyncStatus.InSyncManual));
        }

        [Test]
        public async Task AllLinksInSync_ManualMode_InSyncManual()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            await AddGroupAsync(db, 1, CopyGroupStatus.Active, (false, CopyLinkRecoveryMode.Manual, true));

            Assert.That(await GetSyncStatusAsync(db, 1), Is.EqualTo(CopyGroupSyncStatus.InSyncManual));
        }

        [Test]
        public async Task AllLinksInSync_AutomaticMode_InSyncAutomatic()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            await AddGroupAsync(db, 1, CopyGroupStatus.Active, (false, CopyLinkRecoveryMode.Automatic, true));

            Assert.That(await GetSyncStatusAsync(db, 1), Is.EqualTo(CopyGroupSyncStatus.InSyncAutomatic));
        }

        [Test]
        public async Task OutOfSyncLink_ManualMode_OutOfSyncManual()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            await AddGroupAsync(db, 1, CopyGroupStatus.Active, (true, CopyLinkRecoveryMode.Manual, true));

            Assert.That(await GetSyncStatusAsync(db, 1), Is.EqualTo(CopyGroupSyncStatus.OutOfSyncManual));
        }

        [Test]
        public async Task OutOfSyncLink_AutomaticMode_OutOfSyncAutomatic()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            await AddGroupAsync(db, 1, CopyGroupStatus.Active, (true, CopyLinkRecoveryMode.Automatic, true));

            Assert.That(await GetSyncStatusAsync(db, 1), Is.EqualTo(CopyGroupSyncStatus.OutOfSyncAutomatic));
        }

        [Test]
        public async Task MixedOutOfSyncLinks_OneManualOneAutomatic_OutOfSyncManual()
        {
            // A mix never earns the "fully handled" checkmark - the Manual link still needs a human.
            using var db = InMemoryTrackerContextFactory.Create();
            await AddGroupAsync(db, 1, CopyGroupStatus.Active,
                (true, CopyLinkRecoveryMode.Automatic, true),
                (true, CopyLinkRecoveryMode.Manual, true));

            Assert.That(await GetSyncStatusAsync(db, 1), Is.EqualTo(CopyGroupSyncStatus.OutOfSyncManual));
        }

        [Test]
        public async Task DisabledOutOfSyncLink_Ignored()
        {
            // A disabled link's own out-of-sync state shouldn't affect the group's summary.
            using var db = InMemoryTrackerContextFactory.Create();
            await AddGroupAsync(db, 1, CopyGroupStatus.Active,
                (true, CopyLinkRecoveryMode.Manual, false),
                (false, CopyLinkRecoveryMode.Automatic, true));

            Assert.That(await GetSyncStatusAsync(db, 1), Is.EqualTo(CopyGroupSyncStatus.InSyncAutomatic));
        }
    }
}
