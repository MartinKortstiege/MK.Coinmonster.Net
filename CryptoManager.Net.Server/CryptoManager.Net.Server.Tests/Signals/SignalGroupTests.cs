using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for Signal-Trading ST-3: SignalGroup/SignalLink/SignalLinkSymbolBlock CRUD, the
    /// SizingValue-required-unless-FromSignal validation, pause/resume semantics, and delete-blockades in
    /// both directions (SignalSource<->SignalGroup, UserApiKey<->SignalLink).</summary>
    public class SignalGroupTests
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

        private static SignalSourcesController CreateSourcesController(TrackerContext db, int userId = 1)
        {
            var telegramApiClient = new FakeTelegramBotApiClient();
            ISignalSourceDescriptorRegistry registry = new SignalSourceDescriptorRegistry(new ISignalSourceDescriptor[]
            {
                new ManualSignalSourceDescriptor(),
                new TelegramSignalSourceDescriptor(new ConfigurationBuilder().Build(), telegramApiClient),
                new TradingViewSignalSourceDescriptor()
            });
            var protector = new SignalSourceConfigProtector(new EphemeralDataProtectionProvider());
            var controller = new SignalSourcesController(NullLogger<SignalSourcesController>.Instance, db, registry, protector, telegramApiClient)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return controller;
        }

        private static async Task<(int SourceId, int UserId)> SeedManualSourceAsync(TrackerContext db, int userId = 1)
        {
            var source = new SignalSource { UserId = userId, SourceType = SignalSourceType.Manual, Label = "S1", Enabled = true, Status = SignalSourceStatus.Ok, ConfigJson = "{}", CreatedAt = DateTime.UtcNow };
            db.SignalSources.Add(source);
            await db.SaveChangesAsync();
            return (source.Id, userId);
        }

        private static async Task<int> SeedApiKeyAsync(TrackerContext db, int userId, string environment = "demo")
        {
            var key = new UserApiKey { UserId = userId, Name = "Child", Exchange = "Bybit", Key = "k", Secret = "s", Environment = environment };
            db.UserApiKeys.Add(key);
            await db.SaveChangesAsync();
            return key.Id;
        }

        [Test]
        public async Task AddGroup_ThenGet_ReturnsCreatedGroup()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var controller = CreateController(db, userId);

            var addResult = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "My Group" });
            Assert.That(addResult.Success, Is.True);

            var getResult = await controller.GetGroupAsync(addResult.Data);
            Assert.That(getResult.Success, Is.True);
            Assert.That(getResult.Data!.Name, Is.EqualTo("My Group"));
            Assert.That(getResult.Data.Status, Is.EqualTo(SignalGroupStatus.Active));
            Assert.That(getResult.Data.SignalSourceId, Is.EqualTo(sourceId));
            Assert.That(getResult.Data.PositionMode, Is.EqualTo(SignalGroupPositionMode.Hedge), "default when not specified - preserves today's behavior for a request that doesn't set it");
        }

        [Test]
        public async Task AddGroup_OneWayPositionMode_RoundTrips()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var controller = CreateController(db, userId);

            var addResult = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G", PositionMode = SignalGroupPositionMode.OneWay });
            Assert.That(addResult.Success, Is.True);

            var getResult = await controller.GetGroupAsync(addResult.Data);
            Assert.That(getResult.Data!.PositionMode, Is.EqualTo(SignalGroupPositionMode.OneWay));
        }

        [Test]
        public async Task UpdateGroup_ChangesNameAndPositionMode()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var controller = CreateController(db, userId);
            var groupId = (await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "Original" })).Data;

            var updateResult = await controller.UpdateGroupAsync(groupId, new UpdateSignalGroupRequest { Name = "Renamed", PositionMode = SignalGroupPositionMode.OneWay });
            Assert.That(updateResult.Success, Is.True);

            var getResult = await controller.GetGroupAsync(groupId);
            Assert.That(getResult.Data!.Name, Is.EqualTo("Renamed"));
            Assert.That(getResult.Data.PositionMode, Is.EqualTo(SignalGroupPositionMode.OneWay));
        }

        [Test]
        public async Task UpdateGroup_GroupNotFound_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var result = await controller.UpdateGroupAsync(999, new UpdateSignalGroupRequest { Name = "X" });

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task AddGroup_UnknownSource_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var result = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = 999, Name = "X" });
            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task AddLink_FromSignalMode_NoSizingValueRequired()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var apiKeyId = await SeedApiKeyAsync(db, userId);
            var controller = CreateController(db, userId);

            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G" });
            var result = await controller.AddLinkAsync(group.Data, new AddSignalLinkRequest { ChildApiKeyId = apiKeyId, SizingMode = SignalLinkSizingMode.FromSignal, SizingValue = null });

            Assert.That(result.Success, Is.True, "FromSignal mode must not require SizingValue");
        }

        [TestCase(SignalLinkSizingMode.FixedNotional)]
        [TestCase(SignalLinkSizingMode.EquityPercent)]
        public async Task AddLink_NonFromSignalMode_WithoutSizingValue_ReturnsError(SignalLinkSizingMode mode)
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var apiKeyId = await SeedApiKeyAsync(db, userId);
            var controller = CreateController(db, userId);

            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G" });
            var result = await controller.AddLinkAsync(group.Data, new AddSignalLinkRequest { ChildApiKeyId = apiKeyId, SizingMode = mode, SizingValue = null });

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task AddLink_NegativeMaxSlDistancePct_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var apiKeyId = await SeedApiKeyAsync(db, userId);
            var controller = CreateController(db, userId);

            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G" });
            var result = await controller.AddLinkAsync(group.Data, new AddSignalLinkRequest { ChildApiKeyId = apiKeyId, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 100m, MaxSlDistancePct = -5m });

            Assert.That(result.Success, Is.False);
        }

        [TestCase(SignalLinkLeverageMode.Fixed)]
        [TestCase(SignalLinkLeverageMode.MaxCap)]
        public async Task AddLink_LeverageModeSetWithoutLeverageValue_ReturnsError(SignalLinkLeverageMode mode)
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var apiKeyId = await SeedApiKeyAsync(db, userId);
            var controller = CreateController(db, userId);

            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G" });
            var result = await controller.AddLinkAsync(group.Data, new AddSignalLinkRequest { ChildApiKeyId = apiKeyId, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 100m, LeverageMode = mode, LeverageValue = null });

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task AddLink_LeverageModeNone_NoLeverageValueRequired()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var apiKeyId = await SeedApiKeyAsync(db, userId);
            var controller = CreateController(db, userId);

            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G" });
            var result = await controller.AddLinkAsync(group.Data, new AddSignalLinkRequest { ChildApiKeyId = apiKeyId, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 100m, LeverageMode = SignalLinkLeverageMode.None, LeverageValue = null });

            Assert.That(result.Success, Is.True, "None mode must not require LeverageValue");
        }

        [Test]
        public async Task AddLink_FixedLeverageWithValue_RoundTripsThroughUpdateAndGet()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var apiKeyId = await SeedApiKeyAsync(db, userId);
            var controller = CreateController(db, userId);

            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G" });
            var link = await controller.AddLinkAsync(group.Data, new AddSignalLinkRequest
            {
                ChildApiKeyId = apiKeyId, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 100m,
                OrderType = SignalLinkOrderType.Limit, LeverageMode = SignalLinkLeverageMode.Fixed, LeverageValue = 10m
            });
            Assert.That(link.Success, Is.True);

            var details = await controller.GetGroupAsync(group.Data);
            var savedLink = details.Data!.Links.Single(x => x.Id == link.Data);
            Assert.That(savedLink.OrderType, Is.EqualTo(SignalLinkOrderType.Limit));
            Assert.That(savedLink.LeverageMode, Is.EqualTo(SignalLinkLeverageMode.Fixed));
            Assert.That(savedLink.LeverageValue, Is.EqualTo(10m));
        }

        [Test]
        public async Task AddLink_DuplicateChildInSameGroup_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var apiKeyId = await SeedApiKeyAsync(db, userId);
            var controller = CreateController(db, userId);

            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G" });
            var request = new AddSignalLinkRequest { ChildApiKeyId = apiKeyId, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 100m };
            var first = await controller.AddLinkAsync(group.Data, request);
            Assert.That(first.Success, Is.True);

            var second = await controller.AddLinkAsync(group.Data, request);
            Assert.That(second.Success, Is.False);
        }

        [Test]
        public async Task PauseThenResume_TogglesStatus_NoOpWhenAlreadyInTargetState()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var controller = CreateController(db, userId);
            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G" });

            var pause = await controller.PauseGroupAsync(group.Data);
            Assert.That(pause.Success, Is.True);
            var afterPause = await controller.GetGroupAsync(group.Data);
            Assert.That(afterPause.Data!.Status, Is.EqualTo(SignalGroupStatus.Paused));

            // No-op, already paused - must still succeed without error.
            var pauseAgain = await controller.PauseGroupAsync(group.Data);
            Assert.That(pauseAgain.Success, Is.True);

            var resume = await controller.ResumeGroupAsync(group.Data);
            Assert.That(resume.Success, Is.True);
            var afterResume = await controller.GetGroupAsync(group.Data);
            Assert.That(afterResume.Data!.Status, Is.EqualTo(SignalGroupStatus.Active));
        }

        [Test]
        public async Task SymbolBlock_AddTwice_IsIdempotent_NoDuplicateRow()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var apiKeyId = await SeedApiKeyAsync(db, userId);
            var controller = CreateController(db, userId);
            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G" });
            var link = await controller.AddLinkAsync(group.Data, new AddSignalLinkRequest { ChildApiKeyId = apiKeyId, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 100m });

            var request = new AddSignalLinkSymbolBlockRequest { Symbol = "btcusdt", PositionSide = SharedPositionSide.Long };
            var first = await controller.AddSymbolBlockAsync(group.Data, link.Data, request);
            var second = await controller.AddSymbolBlockAsync(group.Data, link.Data, request);

            Assert.That(first.Success, Is.True);
            Assert.That(second.Success, Is.True);
            Assert.That(first.Data, Is.EqualTo(second.Data), "second add must return the existing block's id, not create a new row");
            Assert.That(await db.SignalLinkSymbolBlocks.CountAsync(), Is.EqualTo(1));
            Assert.That((await db.SignalLinkSymbolBlocks.SingleAsync()).Symbol, Is.EqualTo("BTCUSDT"), "symbol is normalized to uppercase");
        }

        [Test]
        public async Task RemoveSymbolBlock_RemovesRow()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var apiKeyId = await SeedApiKeyAsync(db, userId);
            var controller = CreateController(db, userId);
            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G" });
            var link = await controller.AddLinkAsync(group.Data, new AddSignalLinkRequest { ChildApiKeyId = apiKeyId, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 100m });
            var block = await controller.AddSymbolBlockAsync(group.Data, link.Data, new AddSignalLinkSymbolBlockRequest { Symbol = "ETHUSDT", PositionSide = SharedPositionSide.Short });

            var result = await controller.RemoveSymbolBlockAsync(group.Data, link.Data, block.Data);

            Assert.That(result.Success, Is.True);
            Assert.That(await db.SignalLinkSymbolBlocks.CountAsync(), Is.EqualTo(0));
        }

        [Test]
        public async Task DeleteGroup_Succeeds_NoOpenTradesConceptYet()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var controller = CreateController(db, userId);
            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G" });

            var result = await controller.DeleteGroupAsync(group.Data);

            Assert.That(result.Success, Is.True);
            Assert.That(await db.SignalGroups.CountAsync(), Is.EqualTo(0));
        }

        [Test]
        public async Task DeleteSignalSource_BlockedBySignalGroup_ReturnsErrorWithGroupName()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var groupController = CreateController(db, userId);
            await groupController.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "Blocking Group" });

            var sourcesController = CreateSourcesController(db, userId);
            var result = await sourcesController.DeleteAsync(sourceId);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors!.First().Message, Does.Contain("Blocking Group"));
            Assert.That(await db.SignalSources.CountAsync(), Is.EqualTo(1), "the source must not have been deleted");
        }

        [Test]
        public async Task DeleteSignalSource_NoGroupReferencesIt_Succeeds()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var sourcesController = CreateSourcesController(db, userId);

            var result = await sourcesController.DeleteAsync(sourceId);

            Assert.That(result.Success, Is.True);
            Assert.That(await db.SignalSources.CountAsync(), Is.EqualTo(0));
        }

        [Test]
        public async Task FindBlockingSignalGroupNameForChildAsync_ChildUsedBySignalLink_ReturnsGroupName()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var apiKeyId = await SeedApiKeyAsync(db, userId);
            var controller = CreateController(db, userId);
            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "Child-blocking group" });
            await controller.AddLinkAsync(group.Data, new AddSignalLinkRequest { ChildApiKeyId = apiKeyId, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 50m });

            var resolver = new AccountResolver(db);
            var blockingName = await resolver.FindBlockingSignalGroupNameForChildAsync(userId, apiKeyId);

            Assert.That(blockingName, Is.EqualTo("Child-blocking group"));
        }

        [Test]
        public async Task FindBlockingSignalGroupNameForChildAsync_ChildUnused_ReturnsNull()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var apiKeyId = await SeedApiKeyAsync(db, 1);

            var resolver = new AccountResolver(db);
            var blockingName = await resolver.FindBlockingSignalGroupNameForChildAsync(1, apiKeyId);

            Assert.That(blockingName, Is.Null);
        }

        [Test]
        public async Task Journal_RecordsGroupAndLinkLifecycleEvents()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var (sourceId, userId) = await SeedManualSourceAsync(db);
            var apiKeyId = await SeedApiKeyAsync(db, userId);
            var controller = CreateController(db, userId);

            var group = await controller.AddGroupAsync(new AddSignalGroupRequest { SignalSourceId = sourceId, Name = "G" });
            await controller.AddLinkAsync(group.Data, new AddSignalLinkRequest { ChildApiKeyId = apiKeyId, SizingMode = SignalLinkSizingMode.FixedNotional, SizingValue = 10m });
            await controller.PauseGroupAsync(group.Data);

            var eventTypes = await db.SignalJournalEntries.Select(x => x.EventType).ToListAsync();
            Assert.That(eventTypes, Does.Contain(SignalJournalEventType.GroupCreated));
            Assert.That(eventTypes, Does.Contain(SignalJournalEventType.LinkCreated));
            Assert.That(eventTypes, Does.Contain(SignalJournalEventType.GroupPaused));
        }
    }
}
