using CryptoManager.Net.ApiModels.Requests;
using CryptoManager.Net.Auth;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Email;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Users
{
    public class ProfileTests
    {
        private sealed class FakeEmailSender : IEmailSender
        {
            public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default) => Task.CompletedTask;
        }

        private sealed class FakeTelegramNotifier : ITelegramNotifier
        {
            public List<string> SendTestMessageCalls { get; } = [];
            public bool NextSendTestMessageResult { get; set; } = true;
            public string? NextSendTestMessageError { get; set; }

            public Task NotifyAsync(string message, CancellationToken ct = default) => Task.CompletedTask;
            public Task NotifyAsync(string message, string chatId, CancellationToken ct = default) => Task.CompletedTask;

            public Task<(bool Success, string? Error)> SendTestMessageAsync(string chatId, CancellationToken ct = default)
            {
                SendTestMessageCalls.Add(chatId);
                return Task.FromResult<(bool, string?)>((NextSendTestMessageResult, NextSendTestMessageError));
            }

            public Task NotifyLinkAsync(string text, string url, string chatId, CancellationToken ct = default) => Task.CompletedTask;

            public Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, CancellationToken ct = default) => Task.CompletedTask;
        }

        private static (UsersController Controller, FakeTelegramNotifier TelegramNotifier) CreateController(
            TrackerContext dbContext, int userId, IConfiguration? configuration = null, FakeTelegramBotApiClient? telegramApiClient = null)
        {
            configuration ??= new ConfigurationBuilder().Build();
            var jwtService = new JwtService(configuration);
            var authService = new AuthService(dbContext, jwtService);
            var telegramNotifier = new FakeTelegramNotifier();

            var controller = new UsersController(NullLogger<UsersController>.Instance, configuration, jwtService, authService, new FakeEmailSender(), telegramNotifier, telegramApiClient ?? new FakeTelegramBotApiClient(), dbContext)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return (controller, telegramNotifier);
        }

        private static async Task<User> SeedUserAsync(TrackerContext db, string email = "user@test.com")
        {
            var user = new User { Email = email, Password = "hash", EmailConfirmed = true, CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return user;
        }

        [Test]
        public async Task UpdateProfileAsync_SetsUsernameAndAvatarUrl()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            var (controller, _) = CreateController(db, user.Id);

            var result = await controller.UpdateProfileAsync(new UpdateProfileRequest { Username = "Martin", AvatarUrl = "https://example.com/a.png" }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var updated = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(updated.Username, Is.EqualTo("Martin"));
            Assert.That(updated.AvatarUrl, Is.EqualTo("https://example.com/a.png"));
        }

        [Test]
        public async Task UpdateProfileAsync_BlankValues_ClearsToNull()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            user.Username = "Old";
            user.AvatarUrl = "https://example.com/old.png";
            await db.SaveChangesAsync();
            var (controller, _) = CreateController(db, user.Id);

            var result = await controller.UpdateProfileAsync(new UpdateProfileRequest { Username = "  ", AvatarUrl = "" }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var updated = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(updated.Username, Is.Null);
            Assert.That(updated.AvatarUrl, Is.Null);
        }

        [Test]
        public async Task UpdateNotificationPreferencesAsync_PersistsAllFourFlags()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            var (controller, _) = CreateController(db, user.Id);

            var result = await controller.UpdateNotificationPreferencesAsync(new UpdateNotificationPreferencesRequest
            {
                NotifyInfoEmail = true,
                NotifyInfoTelegram = false,
                NotifyAlertEmail = true,
                NotifyAlertTelegram = false
            }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var updated = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(updated.NotifyInfoEmail, Is.True);
            Assert.That(updated.NotifyInfoTelegram, Is.False);
            Assert.That(updated.NotifyAlertEmail, Is.True);
            Assert.That(updated.NotifyAlertTelegram, Is.False);
        }

        [Test]
        public async Task GetUserAsync_ReturnsProfileAndNotificationFields()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            user.Username = "Martin";
            user.AvatarUrl = "https://example.com/a.png";
            user.NotifyAlertTelegram = true;
            await db.SaveChangesAsync();
            var (controller, _) = CreateController(db, user.Id);

            var result = await controller.GetUserAsync();

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Username, Is.EqualTo("Martin"));
            Assert.That(result.Data!.AvatarUrl, Is.EqualTo("https://example.com/a.png"));
            Assert.That(result.Data!.NotifyAlertTelegram, Is.True);
        }

        [Test]
        public async Task SendTelegramTestMessageAsync_ChatIdConfigured_SendsToSavedChatIdAndReturnsSuccess()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            user.TelegramChatId = "12345";
            await db.SaveChangesAsync();
            var (controller, telegramNotifier) = CreateController(db, user.Id);

            var result = await controller.SendTelegramTestMessageAsync(CancellationToken.None);

            Assert.That(result.Success, Is.True);
            Assert.That(telegramNotifier.SendTestMessageCalls, Is.EqualTo(new[] { "12345" }));
        }

        [Test]
        public async Task SendTelegramTestMessageAsync_NoChatIdConfigured_ReturnsErrorWithoutSending()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            var (controller, telegramNotifier) = CreateController(db, user.Id);

            var result = await controller.SendTelegramTestMessageAsync(CancellationToken.None);

            Assert.That(result.Success, Is.False);
            Assert.That(telegramNotifier.SendTestMessageCalls, Is.Empty);
        }

        [Test]
        public async Task SendTelegramTestMessageAsync_SendFails_ReturnsError()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            user.TelegramChatId = "12345";
            await db.SaveChangesAsync();
            var (controller, telegramNotifier) = CreateController(db, user.Id);
            telegramNotifier.NextSendTestMessageResult = false;

            var result = await controller.SendTelegramTestMessageAsync(CancellationToken.None);

            Assert.That(result.Success, Is.False);
        }

        [Test]
        public async Task UpdateTelegramAlertsTopicIdAsync_PersistsValue()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            var (controller, _) = CreateController(db, user.Id);

            var result = await controller.UpdateTelegramAlertsTopicIdAsync(new UpdateTelegramAlertsTopicRequest { TopicId = "999" }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var updated = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(updated.TelegramAlertsTopicId, Is.EqualTo("999"));
        }

        [Test]
        public async Task UpdateTelegramAlertsTopicIdAsync_BlankValue_ClearsToNull()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            user.TelegramAlertsTopicId = "999";
            await db.SaveChangesAsync();
            var (controller, _) = CreateController(db, user.Id);

            var result = await controller.UpdateTelegramAlertsTopicIdAsync(new UpdateTelegramAlertsTopicRequest { TopicId = "  " }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var updated = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(updated.TelegramAlertsTopicId, Is.Null);
        }

        [Test]
        public async Task DiscoverTelegramTopicsAsync_NoChatIdConfigured_ReturnsError()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            var (controller, _) = CreateController(db, user.Id);

            var result = await controller.DiscoverTelegramTopicsAsync(CancellationToken.None);

            Assert.That(result.Success, Is.False);
        }

        // No "no bot token configured" test here on purpose: TelegramSystemBotTokenResolver also falls back to
        // the CRYPTOMANAGER_TELEGRAM_DEV_APIKEY machine env var (see that resolver's own doc comment) - on a
        // dev machine that happens to have it set, an "empty config" test would silently resolve a real token,
        // proceed to call GetUpdatesAsync, and hang forever against FakeTelegramBotApiClient's unseeded-queue
        // fallback (a real Telegram long-poll blocks on an empty queue; the fake mimics that on purpose - see
        // its own doc comment). The success/no-chat-id tests below already cover this endpoint's real logic;
        // the "no token" branch is the same TelegramSystemBotTokenResolver path exercised elsewhere.

        [Test]
        public async Task DiscoverTelegramTopicsAsync_FiltersByChatIdGroupsByThreadAndTakesLatestMessage()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            user.TelegramChatId = "-100111";
            await db.SaveChangesAsync();

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Telegram:BotToken"] = "system-bot-token" }).Build();
            var telegramApiClient = new FakeTelegramBotApiClient();
            var myChat = new TelegramChatInfo(-100111, "supergroup", "My Group", null);
            var otherChat = new TelegramChatInfo(-100222, "supergroup", "Other Group", null);
            telegramApiClient.UpdatesResults.Enqueue(new(true, new List<TelegramUpdate>
            {
                new(1, TelegramUpdateKind.Message, myChat, 501, "hello topic 5", null, 1_700_000_000, MessageThreadId: 5),
                new(2, TelegramUpdateKind.Message, myChat, 502, "hello topic 5 again", null, 1_700_000_100, MessageThreadId: 5),
                new(3, TelegramUpdateKind.Message, myChat, 503, "hello topic 9", null, 1_700_000_050, MessageThreadId: 9),
                new(4, TelegramUpdateKind.Message, myChat, 504, "no thread - general chat", null, 1_700_000_060),
                new(5, TelegramUpdateKind.Message, otherChat, 505, "different chat entirely", null, 1_700_000_070, MessageThreadId: 7)
            }, null));

            var (controller, _) = CreateController(db, user.Id, configuration, telegramApiClient);

            var result = await controller.DiscoverTelegramTopicsAsync(CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var topics = result.Data!.ToList();
            Assert.That(topics, Has.Count.EqualTo(2), "only topics 5 and 9 from -100111 - not the threadless message, not the other chat's topic 7");
            var topic5 = topics.Single(x => x.ThreadId == 5);
            Assert.That(topic5.LastMessageText, Is.EqualTo("hello topic 5 again"), "the later of the two topic-5 messages");
            var topic9 = topics.Single(x => x.ThreadId == 9);
            Assert.That(topic9.LastMessageText, Is.EqualTo("hello topic 9"));
        }
    }
}
