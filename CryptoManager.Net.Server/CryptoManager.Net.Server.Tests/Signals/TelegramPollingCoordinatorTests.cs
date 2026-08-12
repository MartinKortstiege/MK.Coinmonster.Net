using CryptoManager.Net.Database;
using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.Net;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for TelegramPollingCoordinator (TG-2): one shared getUpdates loop per bot token,
    /// offset persistence/catch-up across a simulated restart, fan-out by chat id, and the hard-vs-soft
    /// failure classification (backoff/Degraded-after-3 vs. immediate hard-auth-error) - all against
    /// FakeTelegramBotApiClient, no real network access.</summary>
    public class TelegramPollingCoordinatorTests
    {
        private sealed class FakeChatHandler : ITelegramChatHandler
        {
            public List<(TelegramFlatMessage Message, bool IsEdit)> Messages { get; } = new();
            public List<(bool Success, int ConsecutiveFailures, bool IsHardAuthError, string? Error)> HealthCalls { get; } = new();

            public Task HandleMessageAsync(TelegramFlatMessage message, bool isEdit, CancellationToken ct)
            {
                Messages.Add((message, isEdit));
                return Task.CompletedTask;
            }

            public Task OnPollHealthAsync(bool success, int consecutiveFailures, bool isHardAuthError, string? error, CancellationToken ct)
            {
                HealthCalls.Add((success, consecutiveFailures, isHardAuthError, error));
                return Task.CompletedTask;
            }
        }

        private static TelegramPollingCoordinator CreateCoordinator(IDbContextFactory<TrackerContext> factory, ITelegramBotApiClient apiClient, int minBackoffSeconds = 0)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Signals:TelegramPollMinBackoffSeconds"] = minBackoffSeconds.ToString(),
                ["Signals:TelegramPollMaxBackoffSeconds"] = "1",
                ["Signals:TelegramPollTimeoutSeconds"] = "0"
            }).Build();
            return new TelegramPollingCoordinator(NullLogger<TelegramPollingCoordinator>.Instance, configuration, factory, apiClient);
        }

        private static async Task WaitUntilAsync(Func<bool> condition, string timeoutMessage, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                    return;
                await Task.Delay(10);
            }
            Assert.Fail(timeoutMessage);
        }

        [Test]
        public async Task RegisterChat_DispatchesAMessageToItsHandler()
        {
            var factory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var apiClient = new FakeTelegramBotApiClient();
            var chat = new TelegramChatInfo(-100111, "supergroup", "Group", null);
            apiClient.UpdatesResults.Enqueue(new(true, new List<TelegramUpdate> { new(1, TelegramUpdateKind.Message, chat, 501, "hello", null, 1_700_000_000) }, null));

            var coordinator = CreateCoordinator(factory, apiClient);
            var handler = new FakeChatHandler();
            using var registration = coordinator.RegisterChat("tok-a", -100111, handler);

            await WaitUntilAsync(() => handler.Messages.Count >= 1, "expected the message to be dispatched");

            Assert.That(handler.Messages[0].Message.ChatId, Is.EqualTo(-100111));
            Assert.That(handler.Messages[0].Message.MessageId, Is.EqualTo(501));
            Assert.That(handler.Messages[0].Message.Text, Is.EqualTo("hello"));
            Assert.That(handler.Messages[0].IsEdit, Is.False);
        }

        [Test]
        public async Task RegisterChat_TokenSharedByTwoChats_OnlyDispatchesToTheMatchingHandler()
        {
            var factory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var apiClient = new FakeTelegramBotApiClient();
            var chatA = new TelegramChatInfo(-100111, "supergroup", "Group A", null);
            var chatB = new TelegramChatInfo(-100222, "channel", "Channel B", null);
            apiClient.UpdatesResults.Enqueue(new(true, new List<TelegramUpdate>
            {
                new(1, TelegramUpdateKind.Message, chatA, 1, "for A", null, 1_700_000_000),
                new(2, TelegramUpdateKind.ChannelPost, chatB, 1, "for B", null, 1_700_000_000)
            }, null));

            var coordinator = CreateCoordinator(factory, apiClient);
            var handlerA = new FakeChatHandler();
            var handlerB = new FakeChatHandler();
            // Same token ("shared-token") for both registrations - this is the "1 loop per token" scenario
            // (e.g. two SignalSources both using SystemBot mode against different chats).
            using var regA = coordinator.RegisterChat("shared-token", -100111, handlerA);
            using var regB = coordinator.RegisterChat("shared-token", -100222, handlerB);

            await WaitUntilAsync(() => handlerA.Messages.Count >= 1 && handlerB.Messages.Count >= 1, "expected both handlers to receive their own chat's message");

            Assert.That(handlerA.Messages, Has.Count.EqualTo(1));
            Assert.That(handlerA.Messages[0].Message.Text, Is.EqualTo("for A"));
            Assert.That(handlerB.Messages, Has.Count.EqualTo(1));
            Assert.That(handlerB.Messages[0].Message.Text, Is.EqualTo("for B"));

            // Only one underlying getUpdates loop for the shared token, not one per registration.
            await Task.Delay(100);
            Assert.That(apiClient.RequestedTokens.Distinct(), Is.EqualTo(new[] { "shared-token" }));
        }

        [Test]
        public async Task RegisterChat_EditedMessage_DispatchedWithIsEditTrue()
        {
            var factory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var apiClient = new FakeTelegramBotApiClient();
            var chat = new TelegramChatInfo(-100111, "supergroup", "Group", null);
            apiClient.UpdatesResults.Enqueue(new(true, new List<TelegramUpdate> { new(1, TelegramUpdateKind.EditedMessage, chat, 501, "edited text", null, 1_700_000_000) }, null));

            var coordinator = CreateCoordinator(factory, apiClient);
            var handler = new FakeChatHandler();
            using var registration = coordinator.RegisterChat("tok-a", -100111, handler);

            await WaitUntilAsync(() => handler.Messages.Count >= 1, "expected the edit to be dispatched");
            Assert.That(handler.Messages[0].IsEdit, Is.True);
        }

        [Test]
        public async Task RegisterChat_ChannelPost_DispatchedAsIsChannelPost()
        {
            var factory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var apiClient = new FakeTelegramBotApiClient();
            var chat = new TelegramChatInfo(-100333, "channel", "Ch", null);
            apiClient.UpdatesResults.Enqueue(new(true, new List<TelegramUpdate> { new(1, TelegramUpdateKind.ChannelPost, chat, 1, "post", null, 1_700_000_000) }, null));

            var coordinator = CreateCoordinator(factory, apiClient);
            var handler = new FakeChatHandler();
            using var registration = coordinator.RegisterChat("tok-c", -100333, handler);

            await WaitUntilAsync(() => handler.Messages.Count >= 1, "expected the channel post to be dispatched");
            Assert.That(handler.Messages[0].Message.IsChannelPost, Is.True);
        }

        [Test]
        public async Task RegisterChat_MessageWithOnlyCaption_TextFallsBackToCaption()
        {
            var factory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var apiClient = new FakeTelegramBotApiClient();
            var chat = new TelegramChatInfo(-100111, "supergroup", "Group", null);
            apiClient.UpdatesResults.Enqueue(new(true, new List<TelegramUpdate> { new(1, TelegramUpdateKind.Message, chat, 1, null, "a caption", 1_700_000_000) }, null));

            var coordinator = CreateCoordinator(factory, apiClient);
            var handler = new FakeChatHandler();
            using var registration = coordinator.RegisterChat("tok-a", -100111, handler);

            await WaitUntilAsync(() => handler.Messages.Count >= 1, "expected the message to be dispatched");
            Assert.That(handler.Messages[0].Message.Text, Is.EqualTo("a caption"));
        }

        [Test]
        public async Task RegisterChat_AfterRestart_ResumesFromThePersistedOffset()
        {
            var dbName = Guid.NewGuid().ToString();
            var factory1 = new TestDbContextFactory(dbName);
            var apiClient1 = new FakeTelegramBotApiClient();
            var chat = new TelegramChatInfo(-100111, "supergroup", "Group", null);
            apiClient1.UpdatesResults.Enqueue(new(true, new List<TelegramUpdate> { new(50, TelegramUpdateKind.Message, chat, 1, "first", null, 1_700_000_000) }, null));

            var coordinator1 = CreateCoordinator(factory1, apiClient1);
            var handler1 = new FakeChatHandler();
            using (var reg1 = coordinator1.RegisterChat("tok-restart", -100111, handler1))
            {
                await WaitUntilAsync(() => handler1.Messages.Count >= 1, "expected the first coordinator to process the seeded update");

                // Handler dispatch happens before the offset is persisted within DispatchBatchAsync (a crash
                // in between would redeliver, not lose, the message - ProcessedSignalEvents is the actual
                // last-line-of-defense against that, same as SignalIngestGate) - wait for the persisted row
                // directly so disposing the registration below doesn't race the still-in-flight DB write.
                await WaitUntilAsync(() =>
                {
                    using var db = factory1.CreateDbContext();
                    return db.TelegramPollStates.Any(x => x.LastUpdateId == 50);
                }, "expected the offset to be persisted before restart");
            }
            // Registration disposed - loop for this token stops.

            // "Restart simulation" - a brand new coordinator instance (and API client) against the same DB,
            // same convention as SignalIngestTests' own restart simulation.
            var factory2 = new TestDbContextFactory(dbName);
            var apiClient2 = new FakeTelegramBotApiClient();
            var coordinator2 = CreateCoordinator(factory2, apiClient2);
            var handler2 = new FakeChatHandler();
            using var reg2 = coordinator2.RegisterChat("tok-restart", -100111, handler2);

            await WaitUntilAsync(() => apiClient2.RequestedOffsets.Count >= 1, "expected the second coordinator to poll at least once");
            Assert.That(apiClient2.RequestedOffsets[0], Is.EqualTo(51), "must resume from LastUpdateId(50) + 1, not start over from null");
        }

        [Test]
        public async Task RegisterChat_ThreeConsecutiveSoftFailures_ReportsDegradedOnTheThird()
        {
            var factory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var apiClient = new FakeTelegramBotApiClient();
            apiClient.UpdatesResults.Enqueue(new(false, null, "network blip 1"));
            apiClient.UpdatesResults.Enqueue(new(false, null, "network blip 2"));
            apiClient.UpdatesResults.Enqueue(new(false, null, "network blip 3"));

            var coordinator = CreateCoordinator(factory, apiClient);
            var handler = new FakeChatHandler();
            using var registration = coordinator.RegisterChat("tok-flaky", -100111, handler);

            await WaitUntilAsync(() => handler.HealthCalls.Count >= 3, "expected 3 health notifications for 3 consecutive failures");

            Assert.That(handler.HealthCalls.Select(x => x.ConsecutiveFailures), Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(handler.HealthCalls.All(x => !x.Success), Is.True);
            Assert.That(handler.HealthCalls.All(x => !x.IsHardAuthError), Is.True, "a transient/unclassified failure must never be treated as a hard auth error");
        }

        [Test]
        public async Task RegisterChat_HardAuthFailure_ReportedImmediatelyAsHardAuthError()
        {
            var factory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var apiClient = new FakeTelegramBotApiClient();
            apiClient.UpdatesResults.Enqueue(new(false, null, "Unauthorized", HttpStatusCode.Unauthorized));

            var coordinator = CreateCoordinator(factory, apiClient);
            var handler = new FakeChatHandler();
            using var registration = coordinator.RegisterChat("tok-badtoken", -100111, handler);

            await WaitUntilAsync(() => handler.HealthCalls.Count >= 1, "expected an immediate health notification for the hard auth failure");

            Assert.That(handler.HealthCalls[0].IsHardAuthError, Is.True);
            Assert.That(handler.HealthCalls[0].Success, Is.False);
        }

        [Test]
        public async Task RegisterChat_RecoversAfterFailure_ReportsSuccessOnTheNextPoll()
        {
            var factory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var apiClient = new FakeTelegramBotApiClient();
            apiClient.UpdatesResults.Enqueue(new(false, null, "blip"));
            apiClient.UpdatesResults.Enqueue(new(true, new List<TelegramUpdate>(), null));

            var coordinator = CreateCoordinator(factory, apiClient);
            var handler = new FakeChatHandler();
            using var registration = coordinator.RegisterChat("tok-recover", -100111, handler);

            await WaitUntilAsync(() => handler.HealthCalls.Count >= 2, "expected a failure then a success notification");

            Assert.That(handler.HealthCalls[0].Success, Is.False);
            Assert.That(handler.HealthCalls[1].Success, Is.True);
        }

        [Test]
        public async Task Dispose_LastHandlerForAToken_StopsRequestingFurtherUpdates()
        {
            var factory = new TestDbContextFactory(Guid.NewGuid().ToString());
            var apiClient = new FakeTelegramBotApiClient();
            apiClient.UpdatesResults.Enqueue(new(true, new List<TelegramUpdate>(), null));

            var coordinator = CreateCoordinator(factory, apiClient);
            var handler = new FakeChatHandler();
            var registration = coordinator.RegisterChat("tok-stop", -100111, handler);

            await WaitUntilAsync(() => apiClient.GetUpdatesCallCount >= 1, "expected at least one poll before disposing");
            registration.Dispose();

            var countAtDispose = apiClient.GetUpdatesCallCount;
            await Task.Delay(200);
            Assert.That(apiClient.GetUpdatesCallCount, Is.EqualTo(countAtDispose), "no further polls once the last registration for a token is disposed");
        }
    }
}
