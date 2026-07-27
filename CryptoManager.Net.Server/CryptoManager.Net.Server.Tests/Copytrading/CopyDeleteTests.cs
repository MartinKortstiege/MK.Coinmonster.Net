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
    public class CopyDeleteTests
    {
        private static CopyController CreateController(CryptoManager.Net.Database.TrackerContext dbContext, int userId)
        {
            var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
            var accountResolver = new FakeAccountResolver();
            var copyJournal = new CopyJournal(dbContext);
            var clientFactory = new FakeChildTradingClientFactory(new FakeExchangeState());
            var volumeCalculator = new VolumeCalculator(configuration);
            var executor = new CopyTradeExecutor(dbContext, copyJournal, accountResolver, clientFactory, volumeCalculator, configuration, NullLogger<CopyTradeExecutor>.Instance);
            var controller = new CopyController(
                NullLogger<CopyController>.Instance,
                dbContext,
                accountResolver,
                copyJournal,
                clientFactory,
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

        private static async Task<CopyLink> AddGroupWithLinkAsync(CryptoManager.Net.Database.TrackerContext dbContext, int userId, int childAccountId = 2)
        {
            var group = new CopyGroup
            {
                UserId = userId,
                Name = "Test Group",
                MasterAccountId = 1,
                Status = CopyGroupStatus.Active,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            dbContext.CopyGroups.Add(group);
            await dbContext.SaveChangesAsync();

            var link = new CopyLink { CopyGroupId = group.Id, ChildAccountId = childAccountId, Factor = 1.0m, Enabled = true };
            dbContext.CopyLinks.Add(link);
            await dbContext.SaveChangesAsync();
            return link;
        }

        private static async Task AddTradeAsync(CryptoManager.Net.Database.TrackerContext dbContext, int linkId, CopyTradeStatus status, string masterOrderId = "1")
        {
            dbContext.CopyTrades.Add(new CopyTrade
            {
                CopyLinkId = linkId,
                MasterOrderId = masterOrderId,
                Symbol = "BTCUSDT",
                BaseAsset = "BTC",
                QuoteAsset = "USDT",
                MasterQty = 1m,
                MasterEntryPrice = 50000m,
                ChildQty = 1m,
                Status = status,
                CreatedAt = DateTime.UtcNow
            });
            await dbContext.SaveChangesAsync();
        }

        // --- Link delete ---

        [Test]
        public async Task DeleteLinkAsync_OnlyCancelledTrades_DeletesSuccessfully()
        {
            // Regression test: Cancelled means "a mirrored entry Limit order was queued but the Master's own
            // order was cancelled before it ever filled - nothing was really opened" (CopyTradeStatus's own
            // doc comment) - a completely normal, safe lifecycle event. Reported live: a link that had ever
            // had one of these could never be deleted again.
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var link = await AddGroupWithLinkAsync(dbContext, 1);
            await AddTradeAsync(dbContext, link.Id, CopyTradeStatus.Cancelled);
            var controller = CreateController(dbContext, 1);

            var result = await controller.DeleteLinkAsync(link.CopyGroupId, link.Id);

            Assert.That(result.Success, Is.True);
            Assert.That(await dbContext.CopyLinks.AnyAsync(x => x.Id == link.Id), Is.False);
        }

        [Test]
        public async Task DeleteLinkAsync_OnlyClosedRejectedErrorTrades_DeletesSuccessfully()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var link = await AddGroupWithLinkAsync(dbContext, 1);
            await AddTradeAsync(dbContext, link.Id, CopyTradeStatus.Closed, "1");
            await AddTradeAsync(dbContext, link.Id, CopyTradeStatus.Rejected, "2");
            await AddTradeAsync(dbContext, link.Id, CopyTradeStatus.Error, "3");
            var controller = CreateController(dbContext, 1);

            var result = await controller.DeleteLinkAsync(link.CopyGroupId, link.Id);

            Assert.That(result.Success, Is.True);
        }

        [Test]
        public async Task DeleteLinkAsync_HasPendingTrade_ReturnsErrorAndDoesNotDelete()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var link = await AddGroupWithLinkAsync(dbContext, 1);
            await AddTradeAsync(dbContext, link.Id, CopyTradeStatus.Pending);
            var controller = CreateController(dbContext, 1);

            var result = await controller.DeleteLinkAsync(link.CopyGroupId, link.Id);

            Assert.That(result.Success, Is.False);
            Assert.That(await dbContext.CopyLinks.AnyAsync(x => x.Id == link.Id), Is.True);
        }

        [Test]
        public async Task DeleteLinkAsync_HasCopiedTrade_ReturnsErrorAndDoesNotDelete()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var link = await AddGroupWithLinkAsync(dbContext, 1);
            await AddTradeAsync(dbContext, link.Id, CopyTradeStatus.Copied);
            var controller = CreateController(dbContext, 1);

            var result = await controller.DeleteLinkAsync(link.CopyGroupId, link.Id);

            Assert.That(result.Success, Is.False);
            Assert.That(await dbContext.CopyLinks.AnyAsync(x => x.Id == link.Id), Is.True);
        }

        // --- Group delete (same underlying check, same fix) ---

        [Test]
        public async Task DeleteGroupAsync_LinkHasOnlyCancelledTrades_DeletesSuccessfully()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var link = await AddGroupWithLinkAsync(dbContext, 1);
            await AddTradeAsync(dbContext, link.Id, CopyTradeStatus.Cancelled);
            var controller = CreateController(dbContext, 1);

            var result = await controller.DeleteGroupAsync(link.CopyGroupId);

            Assert.That(result.Success, Is.True);
            Assert.That(await dbContext.CopyGroups.AnyAsync(x => x.Id == link.CopyGroupId), Is.False);
        }

        [Test]
        public async Task DeleteGroupAsync_LinkHasOpenTrade_ReturnsErrorAndDoesNotDelete()
        {
            using var dbContext = InMemoryTrackerContextFactory.Create();
            var link = await AddGroupWithLinkAsync(dbContext, 1);
            await AddTradeAsync(dbContext, link.Id, CopyTradeStatus.Copied);
            var controller = CreateController(dbContext, 1);

            var result = await controller.DeleteGroupAsync(link.CopyGroupId);

            Assert.That(result.Success, Is.False);
            Assert.That(await dbContext.CopyGroups.AnyAsync(x => x.Id == link.CopyGroupId), Is.True);
        }
    }
}
