using CryptoManager.Net.Signals;

namespace CryptoManager.Net.Server.Tests.TestUtilities
{
    /// <summary>Test double for ITelegramBotApiClient - each method's result is pre-seeded per test, defaulting
    /// to a generic failure ("not configured for this test") so a test that forgets to seed a call gets a
    /// clear, obviously-wrong result rather than a silent null-reference. GetUpdatesAsync is queue-based
    /// (UpdatesResults) since TelegramPollingCoordinator calls it repeatedly in a loop and tests need to
    /// script a sequence (e.g. one batch of messages, then empty forever) - once the queue is drained it
    /// keeps returning an empty success (a quiet, healthy poll), not the "not seeded" failure the other
    /// single-shot methods default to.</summary>
    public class FakeTelegramBotApiClient : ITelegramBotApiClient
    {
        public TelegramApiResult<TelegramBotInfo> MeResult { get; set; } = new(false, null, "GetMeAsync not seeded for this test");
        public TelegramApiResult<TelegramChatInfo> ChatResult { get; set; } = new(false, null, "GetChatAsync not seeded for this test");
        public TelegramApiResult<TelegramChatMemberInfo> ChatMemberResult { get; set; } = new(false, null, "GetChatMemberAsync not seeded for this test");

        public Queue<TelegramApiResult<IReadOnlyList<TelegramUpdate>>> UpdatesResults { get; } = new();
        private static readonly TelegramApiResult<IReadOnlyList<TelegramUpdate>> EmptySuccess = new(true, [], null);

        public List<string> RequestedTokens { get; } = new();
        public List<long?> RequestedOffsets { get; } = new();
        public int GetUpdatesCallCount { get; private set; }

        public Task<TelegramApiResult<TelegramBotInfo>> GetMeAsync(string botToken, CancellationToken ct)
        {
            RequestedTokens.Add(botToken);
            return Task.FromResult(MeResult);
        }

        public Task<TelegramApiResult<TelegramChatInfo>> GetChatAsync(string botToken, long chatId, CancellationToken ct) => Task.FromResult(ChatResult);

        public Task<TelegramApiResult<TelegramChatMemberInfo>> GetChatMemberAsync(string botToken, long chatId, long userId, CancellationToken ct) => Task.FromResult(ChatMemberResult);

        public async Task<TelegramApiResult<IReadOnlyList<TelegramUpdate>>> GetUpdatesAsync(string botToken, long? offset, int timeoutSeconds, CancellationToken ct)
        {
            RequestedTokens.Add(botToken);
            RequestedOffsets.Add(offset);
            GetUpdatesCallCount++;

            if (UpdatesResults.Count > 0)
                return UpdatesResults.Dequeue();

            // Nothing scripted - block like a real long-poll would (Telegram's own getUpdates blocks
            // server-side for up to timeoutSeconds), until the caller cancels (TelegramPollingCoordinator
            // cancels this when a registration is disposed) - returning EmptySuccess() instantly here would
            // make TelegramPollingCoordinator's loop busy-spin as fast as the CPU allows once a test's
            // scripted results run out.
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return EmptySuccess; // unreachable - Task.Delay(Infinite, ct) always throws OperationCanceledException on cancellation
        }
    }
}
