using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Net;

namespace CryptoManager.Net.Server.Tests.Copytrading
{
    public class TelegramAlertingTests
    {
        private sealed class RecordingHandler : HttpMessageHandler
        {
            public List<(string Url, string Body)> Requests { get; } = [];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
                Requests.Add((request.RequestUri!.ToString(), body));
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
        }

        private sealed class ThrowingHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
                => throw new HttpRequestException("simulated network failure");
        }

        private static IConfiguration BuildConfig(string? botToken, string? chatId)
        {
            var values = new Dictionary<string, string?>();
            if (botToken != null)
                values["Telegram:BotToken"] = botToken;
            if (chatId != null)
                values["Telegram:ChatId"] = chatId;
            return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        }

        [Test]
        public async Task NotifyAsync_NoConfig_DoesNotSendRequest()
        {
            var handler = new RecordingHandler();
            var notifier = new TelegramNotifier(new HttpClient(handler), BuildConfig(null, null), NullLogger<TelegramNotifier>.Instance);

            await notifier.NotifyAsync("test");

            Assert.That(handler.Requests, Is.Empty);
        }

        [Test]
        public async Task NotifyAsync_Configured_SendsToTelegramApi()
        {
            var handler = new RecordingHandler();
            var notifier = new TelegramNotifier(new HttpClient(handler), BuildConfig("bot123", "chat456"), NullLogger<TelegramNotifier>.Instance);

            await notifier.NotifyAsync("hello world");

            Assert.That(handler.Requests, Has.Count.EqualTo(1));
            Assert.That(handler.Requests[0].Url, Does.Contain("bot123/sendMessage"));
            Assert.That(handler.Requests[0].Body, Does.Contain("chat456"));
            Assert.That(handler.Requests[0].Body, Does.Contain("hello world"));
        }

        [Test]
        public async Task NotifyAsync_WithTopicId_IncludesMessageThreadIdInPayload()
        {
            var handler = new RecordingHandler();
            var notifier = new TelegramNotifier(new HttpClient(handler), BuildConfig("bot123", "chat456"), NullLogger<TelegramNotifier>.Instance);

            await notifier.NotifyAsync("hello", "chat456", "789");

            Assert.That(handler.Requests, Has.Count.EqualTo(1));
            Assert.That(handler.Requests[0].Body, Does.Contain("\"message_thread_id\":789"));
        }

        [Test]
        public async Task NotifyAsync_TopicIdOverload_NullTopicId_OmitsMessageThreadIdField()
        {
            // Regression guard: a caller that passes null (today's unchanged behavior) must produce byte-
            // for-byte the same payload as the 3-arg overload - no empty/zero message_thread_id ever sent.
            var handler = new RecordingHandler();
            var notifier = new TelegramNotifier(new HttpClient(handler), BuildConfig("bot123", "chat456"), NullLogger<TelegramNotifier>.Instance);

            await notifier.NotifyAsync("hello", "chat456", topicId: null);

            Assert.That(handler.Requests, Has.Count.EqualTo(1));
            Assert.That(handler.Requests[0].Body, Does.Not.Contain("message_thread_id"));
        }

        [Test]
        public async Task NotifyWithPhotoAsync_WithTopicId_IncludesMessageThreadIdInPayload()
        {
            var handler = new RecordingHandler();
            var notifier = new TelegramNotifier(new HttpClient(handler), BuildConfig("bot123", "chat456"), NullLogger<TelegramNotifier>.Instance);

            await notifier.NotifyWithPhotoAsync("https://example.com/icon.png", "caption", "chat456", "42");

            Assert.That(handler.Requests, Has.Count.EqualTo(1));
            Assert.That(handler.Requests[0].Url, Does.Contain("sendPhoto"));
            Assert.That(handler.Requests[0].Body, Does.Contain("\"message_thread_id\":42"));
        }

        [Test]
        public async Task NotifyAsync_HttpFailure_DoesNotThrow()
        {
            var notifier = new TelegramNotifier(new HttpClient(new ThrowingHandler()), BuildConfig("bot123", "chat456"), NullLogger<TelegramNotifier>.Instance);

            Assert.DoesNotThrowAsync(async () => await notifier.NotifyAsync("hello"));
        }

        private sealed class FakeJournal : ICopyJournal
        {
            public List<CopyJournalLevel> LoggedLevels { get; } = [];

            public Task LogAsync(int userId, int copyGroupId, int? copyTradeId, CopyJournalLevel level, CopyJournalEventType eventType, object? before, object? after, CancellationToken ct = default)
            {
                LoggedLevels.Add(level);
                return Task.CompletedTask;
            }
        }

        private sealed class FakeNotifier : ITelegramNotifier
        {
            public List<string> Messages { get; } = [];

            public Task NotifyAsync(string message, CancellationToken ct = default)
            {
                Messages.Add(message);
                return Task.CompletedTask;
            }

            public Task NotifyAsync(string message, string chatId, CancellationToken ct = default)
            {
                Messages.Add($"[{chatId}] {message}");
                return Task.CompletedTask;
            }

            public Task<(bool Success, string? Error)> SendTestMessageAsync(string chatId, CancellationToken ct = default) => Task.FromResult<(bool, string?)>((true, null));

            public Task NotifyLinkAsync(string text, string url, string chatId, CancellationToken ct = default)
            {
                Messages.Add($"[{chatId}] {text} {url}");
                return Task.CompletedTask;
            }

            public Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, CancellationToken ct = default) => Task.CompletedTask;
        }

        [Test]
        public async Task Decorator_InfoLevel_WritesJournalButDoesNotNotify()
        {
            var journal = new FakeJournal();
            var notifier = new FakeNotifier();
            var decorator = new CopyJournalTelegramDecorator(journal, notifier);

            await decorator.LogAsync(1, 2, null, CopyJournalLevel.Info, CopyJournalEventType.Copied, null, null);

            Assert.That(journal.LoggedLevels, Has.Count.EqualTo(1));
            Assert.That(notifier.Messages, Is.Empty);
        }

        [TestCase(CopyJournalLevel.Warning)]
        [TestCase(CopyJournalLevel.Error)]
        public async Task Decorator_WarningOrError_WritesJournalAndNotifies(CopyJournalLevel level)
        {
            var journal = new FakeJournal();
            var notifier = new FakeNotifier();
            var decorator = new CopyJournalTelegramDecorator(journal, notifier);

            await decorator.LogAsync(1, 2, null, level, CopyJournalEventType.DailyLimitExceeded, null, new { Reason = "test" });

            Assert.That(journal.LoggedLevels, Has.Count.EqualTo(1));
            Assert.That(notifier.Messages, Has.Count.EqualTo(1));
            Assert.That(notifier.Messages[0], Does.Contain("DailyLimitExceeded"));
        }
    }
}
