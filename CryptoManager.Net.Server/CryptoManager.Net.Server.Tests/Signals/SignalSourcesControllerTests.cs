using CryptoManager.Net.Controllers;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Text.Json;

namespace CryptoManager.Net.Server.Tests.Signals
{
    public class SignalSourcesControllerTests
    {
        private static SignalSourcesController CreateController(TrackerContext dbContext, int userId = 1, FakeTelegramBotApiClient? telegramApiClient = null, IConfiguration? configuration = null)
        {
            telegramApiClient ??= new FakeTelegramBotApiClient();
            configuration ??= new ConfigurationBuilder().Build();
            ISignalSourceDescriptorRegistry registry = new SignalSourceDescriptorRegistry(new ISignalSourceDescriptor[]
            {
                new ManualSignalSourceDescriptor(),
                new TelegramSignalSourceDescriptor(configuration, telegramApiClient),
                new TradingViewSignalSourceDescriptor()
            });
            var protector = new SignalSourceConfigProtector(new EphemeralDataProtectionProvider());

            var controller = new SignalSourcesController(NullLogger<SignalSourcesController>.Instance, dbContext, registry, protector, telegramApiClient)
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
        public async Task UpdateAsync_OwnBotSourceWithBlankBotTokenInRequest_KeepsExistingTokenAndSucceeds()
        {
            // Regression guard for the live-found bug: ValidateConfig used to run against the raw request
            // BEFORE secret fields were merged with the existing stored value, so any update that only
            // touches a non-secret field (e.g. the Telegram chat-setup assistant saving ChatId) failed with
            // "BotToken is required when BotTokenMode is OwnBot" even though BotToken was never being
            // cleared - it just wasn't resent, per the documented "blank secret = keep unchanged" convention.
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var id = (await controller.AddAsync(new AddSignalSourceRequest
            {
                SourceType = "Telegram",
                Label = "T",
                Enabled = true,
                Config = new() { ["BotTokenMode"] = "OwnBot", ["BotToken"] = "123456789:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" }
            })).Data;

            var updateResult = await controller.UpdateAsync(id, new UpdateSignalSourceRequest
            {
                Label = "T",
                Enabled = true,
                Config = new() { ["BotTokenMode"] = "OwnBot", ["ChatId"] = "-1001234567890" } // BotToken deliberately omitted, same as the chat-setup dialog
            });

            Assert.That(updateResult.Success, Is.True);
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
        public async Task TestAsync_TelegramSourceSystemBotWithConfiguredToken_UsesItAndSurfacesGetMeFailure()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            // Explicit Telegram:BotToken in config (not relying on/clearing the real machine's
            // CRYPTOMANAGER_TELEGRAM_DEV_APIKEY env var, which TelegramSystemBotTokenResolver falls back to
            // and which a dev machine may legitimately have set - see that resolver's own doc comment for
            // the "config always wins" precedence this test relies on for a deterministic result).
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Telegram:BotToken"] = "system-bot-token" }).Build();
            var telegramApiClient = new FakeTelegramBotApiClient { MeResult = new(false, null, "Unauthorized") };
            var controller = CreateController(db, telegramApiClient: telegramApiClient, configuration: configuration);

            var id = (await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Telegram", Label = "T", Enabled = true, Config = new() { ["BotTokenMode"] = "SystemBot" } })).Data;
            var testResult = await controller.TestAsync(id, CancellationToken.None);

            Assert.That(testResult.Success, Is.False);
            var source = (await controller.ListAsync()).Data!.Single();
            Assert.That(source.Status, Is.EqualTo("Error"));
            Assert.That(source.LastError, Does.Contain("Unauthorized"));
            Assert.That(telegramApiClient.RequestedTokens, Has.Count.EqualTo(1).And.Contains("system-bot-token"), "SystemBot mode must resolve the configured system token, never a per-source one");
        }

        [Test]
        public async Task TestAsync_TelegramSourceOwnBotValidTokenNoChatYet_Succeeds()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var telegramApiClient = new FakeTelegramBotApiClient { MeResult = new(true, new TelegramBotInfo(123, "my_bot"), null) };
            var controller = CreateController(db, telegramApiClient: telegramApiClient);

            var id = (await controller.AddAsync(new AddSignalSourceRequest
            {
                SourceType = "Telegram",
                Label = "T",
                Enabled = true,
                Config = new() { ["BotTokenMode"] = "OwnBot", ["BotToken"] = "123456789:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" }
            })).Data;
            var testResult = await controller.TestAsync(id, CancellationToken.None);

            Assert.That(testResult.Success, Is.True, "no ChatId yet - only the token itself can be verified at this stage");
            var source = (await controller.ListAsync()).Data!.Single();
            Assert.That(source.Status, Is.EqualTo("Ok"));
        }

        [Test]
        public async Task AddAsync_TelegramSourceSameOwnBotTokenAndChatIdAsAnotherSource_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            const string token = "123456789:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

            var first = await controller.AddAsync(new AddSignalSourceRequest
            {
                SourceType = "Telegram",
                Label = "First",
                Enabled = true,
                Config = new() { ["BotTokenMode"] = "OwnBot", ["BotToken"] = token, ["ChatId"] = "-1001234567890" }
            });
            Assert.That(first.Success, Is.True);

            var second = await controller.AddAsync(new AddSignalSourceRequest
            {
                SourceType = "Telegram",
                Label = "Second",
                Enabled = true,
                Config = new() { ["BotTokenMode"] = "OwnBot", ["BotToken"] = token, ["ChatId"] = "-1001234567890" }
            });

            Assert.That(second.Success, Is.False);
            Assert.That(second.Errors.First().Message, Does.Contain("First"));
        }

        [Test]
        public async Task AddAsync_TelegramSourceSameChatDifferentToken_Succeeds()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);

            var first = await controller.AddAsync(new AddSignalSourceRequest
            {
                SourceType = "Telegram",
                Label = "First",
                Enabled = true,
                Config = new() { ["BotTokenMode"] = "OwnBot", ["BotToken"] = "111111111:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", ["ChatId"] = "-1001234567890" }
            });
            var second = await controller.AddAsync(new AddSignalSourceRequest
            {
                SourceType = "Telegram",
                Label = "Second",
                Enabled = true,
                Config = new() { ["BotTokenMode"] = "OwnBot", ["BotToken"] = "222222222:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB", ["ChatId"] = "-1001234567890" }
            });

            Assert.That(first.Success, Is.True);
            Assert.That(second.Success, Is.True, "different OwnBot tokens for the same chat are a different underlying bot identity, not a duplicate");
        }

        [Test]
        public async Task DiscoverTelegramChatsAsync_NonTelegramSource_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = (await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Manual", Label = "M", Enabled = true })).Data;

            var result = await controller.DiscoverTelegramChatsAsync(id, CancellationToken.None);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task DiscoverTelegramChatsAsync_DeduplicatesRepeatedChatsAcrossUpdates()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var telegramApiClient = new FakeTelegramBotApiClient();
            var group1 = new TelegramChatInfo(-100111, "supergroup", "Trading Group", null);
            var group2 = new TelegramChatInfo(-100222, "channel", "Signals Channel", null);
            telegramApiClient.UpdatesResults.Enqueue(new(true, new List<TelegramUpdate>
            {
                new(1, TelegramUpdateKind.Message, group1, 501, "hello", null, 1_700_000_000),
                new(2, TelegramUpdateKind.Message, group1, 502, "hello again", null, 1_700_000_001),
                new(3, TelegramUpdateKind.ChannelPost, group2, 601, "signal text", null, 1_700_000_002)
            }, null));
            var controller = CreateController(db, telegramApiClient: telegramApiClient);
            var id = (await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Telegram", Label = "T", Enabled = true, Config = new() { ["BotTokenMode"] = "OwnBot", ["BotToken"] = "123456789:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" } })).Data;

            var result = await controller.DiscoverTelegramChatsAsync(id, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var chats = result.Data!.ToList();
            Assert.That(chats, Has.Count.EqualTo(2));
            Assert.That(chats.Select(x => x.ChatId), Is.EquivalentTo(new[] { -100111L, -100222L }));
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

        private static async Task<int> AddTelegramSourceAsync(SignalSourcesController controller, string label = "T")
            => (await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Telegram", Label = label, Enabled = true, Config = new() { ["BotTokenMode"] = "OwnBot", ["BotToken"] = "123456789:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" } })).Data;

        [Test]
        public async Task AddTelegramTemplateAsync_ValidTemplate_AppearsInList()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = await AddTelegramSourceAsync(controller);

            var addResult = await controller.AddTelegramTemplateAsync(id, new SaveTelegramParseTemplateRequest { Order = 1, Name = "Open", Pattern = "{side} {symbol} Entry {entry}", Action = "Open", Enabled = true });
            Assert.That(addResult.Success, Is.True);

            var list = (await controller.GetTelegramTemplatesAsync(id)).Data!.ToList();
            Assert.That(list, Has.Count.EqualTo(1));
            Assert.That(list[0].Name, Is.EqualTo("Open"));
            Assert.That(list[0].Action, Is.EqualTo("Open"));
        }

        [Test]
        public async Task AddTelegramTemplateAsync_UnbalancedBracket_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = await AddTelegramSourceAsync(controller);

            var result = await controller.AddTelegramTemplateAsync(id, new SaveTelegramParseTemplateRequest { Order = 1, Name = "Broken", Pattern = "{side} {symbol Entry {entry}", Action = "Open", Enabled = true });

            Assert.That(result.Success, Is.False);
            Assert.That((await controller.GetTelegramTemplatesAsync(id)).Data, Is.Empty);
        }

        [Test]
        public async Task AddTelegramTemplateAsync_UnknownAction_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = await AddTelegramSourceAsync(controller);

            var result = await controller.AddTelegramTemplateAsync(id, new SaveTelegramParseTemplateRequest { Order = 1, Name = "X", Pattern = "{symbol}", Action = "NotARealAction", Enabled = true });

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task AddTelegramTemplateAsync_NonTelegramSource_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = (await controller.AddAsync(new AddSignalSourceRequest { SourceType = "Manual", Label = "M", Enabled = true })).Data;

            var result = await controller.AddTelegramTemplateAsync(id, new SaveTelegramParseTemplateRequest { Order = 1, Name = "X", Pattern = "{symbol}", Action = "Open", Enabled = true });

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task UpdateTelegramTemplateAsync_ChangesFields()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = await AddTelegramSourceAsync(controller);
            var templateId = (await controller.AddTelegramTemplateAsync(id, new SaveTelegramParseTemplateRequest { Order = 1, Name = "Old", Pattern = "{symbol}", Action = "Open", Enabled = true })).Data;

            var updateResult = await controller.UpdateTelegramTemplateAsync(id, templateId, new SaveTelegramParseTemplateRequest { Order = 2, Name = "New", Pattern = "Close {symbol}", Action = "Close", Enabled = false });
            Assert.That(updateResult.Success, Is.True);

            var template = (await controller.GetTelegramTemplatesAsync(id)).Data!.Single();
            Assert.That(template.Name, Is.EqualTo("New"));
            Assert.That(template.Order, Is.EqualTo(2));
            Assert.That(template.Action, Is.EqualTo("Close"));
            Assert.That(template.Enabled, Is.False);
        }

        [Test]
        public async Task UpdateTelegramTemplateAsync_UnknownTemplateId_ReturnsError()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = await AddTelegramSourceAsync(controller);

            var result = await controller.UpdateTelegramTemplateAsync(id, 999, new SaveTelegramParseTemplateRequest { Order = 1, Name = "X", Pattern = "{symbol}", Action = "Open", Enabled = true });

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task DeleteTelegramTemplateAsync_RemovesTemplate()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = await AddTelegramSourceAsync(controller);
            var templateId = (await controller.AddTelegramTemplateAsync(id, new SaveTelegramParseTemplateRequest { Order = 1, Name = "X", Pattern = "{symbol}", Action = "Open", Enabled = true })).Data;

            var deleteResult = await controller.DeleteTelegramTemplateAsync(id, templateId);

            Assert.That(deleteResult.Success, Is.True);
            Assert.That((await controller.GetTelegramTemplatesAsync(id)).Data, Is.Empty);
        }

        [Test]
        public async Task PreviewTelegramTemplatesAsync_ReturnsOneResultPerDraftTemplateInOrder()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = await AddTelegramSourceAsync(controller);

            var result = await controller.PreviewTelegramTemplatesAsync(id, new PreviewTelegramTemplatesRequest
            {
                SampleText = "LONG BTCUSDT Entry 42000",
                Templates =
                [
                    new SaveTelegramParseTemplateRequest { Order = 1, Name = "Close", Pattern = "Close {symbol}", Action = "Close", Enabled = true },
                    new SaveTelegramParseTemplateRequest { Order = 2, Name = "Open", Pattern = "{side} {symbol} Entry {entry}", Action = "Open", Enabled = true }
                ]
            });

            Assert.That(result.Success, Is.True);
            var results = result.Data!;
            Assert.That(results, Has.Count.EqualTo(2), "preview never stops at the first match - every draft template gets its own result");
            Assert.That(results[0].Matched, Is.False);
            Assert.That(results[1].Matched, Is.True);
            Assert.That(results[1].Symbol, Is.EqualTo("BTCUSDT"));
        }

        [Test]
        public async Task GetTelegramRecentMessagesAsync_ReadsFromTheJournalNewestFirst()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = await AddTelegramSourceAsync(controller);

            db.SignalJournalEntries.Add(new SignalJournalEntry
            {
                UserId = 1, SignalSourceId = id, Timestamp = DateTime.UtcNow.AddMinutes(-5), Level = SignalJournalLevel.Info, EventType = SignalJournalEventType.Unparsed,
                MessageJson = JsonSerializer.Serialize(new { Before = (object?)null, After = new { Text = "older message" } })
            });
            db.SignalJournalEntries.Add(new SignalJournalEntry
            {
                UserId = 1, SignalSourceId = id, Timestamp = DateTime.UtcNow, Level = SignalJournalLevel.Info, EventType = SignalJournalEventType.Received,
                MessageJson = JsonSerializer.Serialize(new { Before = (object?)null, After = new { RawPayload = "newer message" } })
            });
            await db.SaveChangesAsync();

            var result = await controller.GetTelegramRecentMessagesAsync(id);

            Assert.That(result.Success, Is.True);
            var messages = result.Data!.ToList();
            Assert.That(messages, Has.Count.EqualTo(2));
            Assert.That(messages[0].Text, Is.EqualTo("newer message"), "newest first");
            Assert.That(messages[1].Text, Is.EqualTo("older message"));
        }

        [Test]
        public async Task AddTelegramTestCaseAsync_ThenGet_ReturnsIt()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = await AddTelegramSourceAsync(controller);

            var addResult = await controller.AddTelegramTestCaseAsync(id, new AddTelegramParserTestCaseRequest
            {
                Text = "LONG BTCUSDT Entry 42000",
                Expected = new ApiTelegramParseResult { Matched = true, Action = "Open", Symbol = "BTCUSDT", Side = "Long", Entry = 42000m, Confidence = 1.0m }
            });
            Assert.That(addResult.Success, Is.True);

            var testCase = (await controller.GetTelegramTestCasesAsync(id)).Data!.Single();
            Assert.That(testCase.Text, Is.EqualTo("LONG BTCUSDT Entry 42000"));
            Assert.That(testCase.Expected.Symbol, Is.EqualTo("BTCUSDT"));
        }

        [Test]
        public async Task DeleteTelegramTestCaseAsync_RemovesIt()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = await AddTelegramSourceAsync(controller);
            var testCaseId = (await controller.AddTelegramTestCaseAsync(id, new AddTelegramParserTestCaseRequest { Text = "x", Expected = new ApiTelegramParseResult() })).Data;

            var deleteResult = await controller.DeleteTelegramTestCaseAsync(id, testCaseId);

            Assert.That(deleteResult.Success, Is.True);
            Assert.That((await controller.GetTelegramTestCasesAsync(id)).Data, Is.Empty);
        }

        [Test]
        public async Task RunTelegramTestCasesAsync_ComparesAgainstSavedTemplatesAndReportsPassFail()
        {
            using var db = InMemoryTrackerContextFactory.Create();
            var controller = CreateController(db);
            var id = await AddTelegramSourceAsync(controller);
            await controller.AddTelegramTemplateAsync(id, new SaveTelegramParseTemplateRequest { Order = 1, Name = "Open", Pattern = "{side} {symbol} Entry {entry}", Action = "Open", Enabled = true });

            await controller.AddTelegramTestCaseAsync(id, new AddTelegramParserTestCaseRequest
            {
                Text = "LONG BTCUSDT Entry 42000",
                Expected = new ApiTelegramParseResult { Matched = true, Action = "Open", Symbol = "BTCUSDT", Side = "Long", Entry = 42000m, Confidence = 1.0m }
            });
            await controller.AddTelegramTestCaseAsync(id, new AddTelegramParserTestCaseRequest
            {
                Text = "LONG BTCUSDT Entry 42000",
                Expected = new ApiTelegramParseResult { Matched = true, Action = "Open", Symbol = "ETHUSDT", Side = "Long", Entry = 42000m, Confidence = 1.0m }
            });

            var result = await controller.RunTelegramTestCasesAsync(id);

            Assert.That(result.Success, Is.True);
            var outcomes = result.Data!;
            Assert.That(outcomes, Has.Count.EqualTo(2));
            Assert.That(outcomes[0].Passed, Is.True);
            Assert.That(outcomes[1].Passed, Is.False, "expected symbol ETHUSDT does not match the actual parsed BTCUSDT");
        }
    }
}
