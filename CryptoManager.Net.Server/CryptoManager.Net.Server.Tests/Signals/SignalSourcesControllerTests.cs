using CryptoManager.Net.Controllers;
using CryptoManager.Net.Database;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Signals
{
    public class SignalSourcesControllerTests
    {
        private static SignalSourcesController CreateController(TrackerContext dbContext, int userId = 1)
        {
            ISignalSourceDescriptorRegistry registry = new SignalSourceDescriptorRegistry(new ISignalSourceDescriptor[]
            {
                new ManualSignalSourceDescriptor(),
                new TelegramSignalSourceDescriptor(),
                new TradingViewSignalSourceDescriptor()
            });
            var protector = new SignalSourceConfigProtector(new EphemeralDataProtectionProvider());

            var controller = new SignalSourcesController(NullLogger<SignalSourcesController>.Instance, dbContext, registry, protector)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return controller;
        }

        [Test]
        public async Task AddAsync_ThenList_ReturnsTheCreatedSource()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var addResult = await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Manual", Label = "My Manual Source", Enabled = true });
            Assert.That(addResult.Success, Is.True);

            var listResult = await controller.ListAsync();
            Assert.That(listResult.Success, Is.True);
            var source = listResult.Data!.Single();
            Assert.That(source.Label, Is.EqualTo("My Manual Source"));
            Assert.That(source.SourceType, Is.EqualTo("Manual"));
            Assert.That(source.Status, Is.EqualTo("Ok"), "a newly created source defaults to Ok until a test proves otherwise");
            Assert.That(source.Enabled, Is.True);
        }

        [Test]
        public async Task AddAsync_DuplicateLabelForSameUser_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db, userId: 1);

            await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Manual", Label = "Dup", Enabled = true });
            var second = await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Telegram", Label = "Dup", Enabled = true });

            Assert.That(second.Success, Is.False);
            Assert.That(second.Errors.First().Code, Is.EqualTo("-10032"));
        }

        [Test]
        public async Task AddAsync_SameLabelDifferentUsers_BothSucceed()
        {
            using var db = InMemoryTrackerContextFactory.Create();

            var resultUser1 = await CreateController(db, userId: 1).AddAsync(new AddSignalSourceRequest { SourceType = "Manual", Label = "Shared Label", Enabled = true });
            var resultUser2 = await CreateController(db, userId: 2).AddAsync(new AddSignalSourceRequest { SourceType = "Manual", Label = "Shared Label", Enabled = true });

            Assert.That(resultUser1.Success, Is.True);
            Assert.That(resultUser2.Success, Is.True, "the Label-unique constraint is scoped per user, not global");
        }

        [Test]
        public async Task AddAsync_UnknownSourceType_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var result = await controller.AddAsync(new AddSignalSourceRequest { SourceType = "NotARealType", Label = "X", Enabled = true });

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task UpdateAsync_SourceNotFound_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var result = await controller.UpdateAsync(999, new UpdateSignalSourceRequest { Label = "X", Enabled = true });

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.First().Code, Is.EqualTo("-10031"));
        }

        [Test]
        public async Task UpdateAsync_RenameToExistingLabel_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var firstId = (await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Manual", Label = "First", Enabled = true })).Data;
            await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Manual", Label = "Second", Enabled = true });

            var result = await controller.UpdateAsync(firstId, new UpdateSignalSourceRequest { Label = "Second", Enabled = true });

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.First().Code, Is.EqualTo("-10032"));
        }

        [Test]
        public async Task UpdateAsync_ChangesLabelAndEnabled()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var id = (await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Manual", Label = "Original", Enabled = true })).Data;
            var updateResult = await controller.UpdateAsync(id, new UpdateSignalSourceRequest { Label = "Renamed", Enabled = false });
            Assert.That(updateResult.Success, Is.True);

            var source = (await controller.ListAsync()).Data!.Single();
            Assert.That(source.Label, Is.EqualTo("Renamed"));
            Assert.That(source.Enabled, Is.False);
        }

        [Test]
        public async Task DeleteAsync_RemovesTheSource()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var id = (await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Manual", Label = "ToDelete", Enabled = true })).Data;
            var deleteResult = await controller.DeleteAsync(id);

            Assert.That(deleteResult.Success, Is.True);
            Assert.That((await controller.ListAsync()).Data, Is.Empty);
        }

        [Test]
        public async Task DeleteAsync_AlreadyGone_IsIdempotentAndReturnsOk()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var result = await controller.DeleteAsync(999);

            Assert.That(result.Success, Is.True, "matches ApiKeysController's DeleteAsync convention - deleting an already-gone id is a no-op success, not an error");
        }

        [Test]
        public async Task TestAsync_ManualSource_SucceedsAndKeepsStatusOk()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var id = (await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Manual", Label = "M", Enabled = true })).Data;
            var testResult = await controller.TestAsync(id, CancellationToken.None);

            Assert.That(testResult.Success, Is.True);
            var source = (await controller.ListAsync()).Data!.Single();
            Assert.That(source.Status, Is.EqualTo("Ok"));
            Assert.That(source.LastActivityAt, Is.Not.Null);
        }

        [Test]
        public async Task TestAsync_TelegramSource_FailsAsNotYetImplemented_AndSetsStatusError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var id = (await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Telegram", Label = "T", Enabled = true })).Data;
            var testResult = await controller.TestAsync(id, CancellationToken.None);

            Assert.That(testResult.Success, Is.False);
            var source = (await controller.ListAsync()).Data!.Single();
            Assert.That(source.Status, Is.EqualTo("Error"));
            Assert.That(source.LastError, Does.Contain("not yet implemented"));
        }

        [Test]
        public void GetDescriptors_ReturnsAllThreeSourceTypes()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var result = controller.GetDescriptors();

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Select(x => x.SourceType), Is.EquivalentTo(new[] { "Manual", "Telegram", "TradingView" }));
        }
    }
}
