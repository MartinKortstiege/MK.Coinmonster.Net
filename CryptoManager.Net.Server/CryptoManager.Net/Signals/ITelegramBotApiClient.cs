using System.Net;

namespace CryptoManager.Net.Signals
{
    /// <summary>StatusCode is the raw HTTP status of the response (set even on failure) - TG-2 uses it to
    /// tell a hard auth failure (401/403 - token revoked/bot removed, retrying is pointless) apart from a
    /// transient one (timeout/5xx - worth backing off and retrying). Null only if the request itself never
    /// got an HTTP response (network failure/exception).</summary>
    public record TelegramApiResult<T>(bool Success, T? Data, string? Error, HttpStatusCode? StatusCode = null);

    public record TelegramBotInfo(long Id, string Username);

    /// <summary>Type is Telegram's own chat.type: "private" | "group" | "supergroup" | "channel".</summary>
    public record TelegramChatInfo(long Id, string Type, string? Title, string? Username);

    /// <summary>Status is Telegram's own ChatMember.status: "creator" | "administrator" | "member" |
    /// "restricted" | "left" | "kicked".</summary>
    public record TelegramChatMemberInfo(string Status);

    public enum TelegramUpdateKind { Message, ChannelPost, EditedMessage, EditedChannelPost }

    /// <summary>One update from getUpdates that carried a chat (message/channel_post/edited_message/
    /// edited_channel_post) - already flattened to just the fields TG-1's chat-discovery wizard and TG-2's
    /// ingest pipeline need, not a full Telegram Update object. Date is Telegram's own Unix-seconds
    /// timestamp (TG-2's freshness-window check). Not deduplicated here - callers dedupe/act on UpdateId
    /// themselves (discover-chats by ChatId; TelegramPollingCoordinator by persisting the offset).
    /// ReplyToMessageId (TG-4) is Telegram's own reply_to_message.message_id when this message is a native
    /// reply to an earlier one in the same chat - null otherwise. MessageThreadId is Telegram's own
    /// message_thread_id - which Forum "topic" this message belongs to, within a Forum-mode supergroup - null
    /// for a chat with no topics/the General topic. Used by the personal-notifications topic-discovery
    /// wizard (Telegram-Themen feature), not the Signal-Trading ingest pipeline.</summary>
    public record TelegramUpdate(long UpdateId, TelegramUpdateKind Kind, TelegramChatInfo Chat, long MessageId, string? Text, string? Caption, long Date, long? ReplyToMessageId = null, long? MessageThreadId = null);

    /// <summary>Thin wrapper over the Telegram Bot API's HTTP surface (https://api.telegram.org/bot{token}/...)
    /// - narrow, project-owned seam (not a generic Telegram Bot API NuGet client) so TestConnectionAsync/the
    /// chat-discovery endpoint/TelegramPollingCoordinator can all be exercised against a fake HttpMessageHandler
    /// in tests without any real network access, same "seam over the real thing" posture as IChildTradingClient
    /// for exchange calls.</summary>
    public interface ITelegramBotApiClient
    {
        Task<TelegramApiResult<TelegramBotInfo>> GetMeAsync(string botToken, CancellationToken ct);
        Task<TelegramApiResult<TelegramChatInfo>> GetChatAsync(string botToken, long chatId, CancellationToken ct);
        Task<TelegramApiResult<TelegramChatMemberInfo>> GetChatMemberAsync(string botToken, long chatId, long userId, CancellationToken ct);

        /// <summary>offset == null replays whatever's still in the queue (TG-1's one-shot chat-discovery
        /// wizard usage - see that story's plan Design-Entscheidung #6). offset != null is TG-2's real
        /// polling loop usage - pass LastUpdateId + 1 so Telegram never redelivers an already-acknowledged
        /// update. timeoutSeconds is Telegram's own long-poll wait if the queue is currently empty.</summary>
        Task<TelegramApiResult<IReadOnlyList<TelegramUpdate>>> GetUpdatesAsync(string botToken, long? offset, int timeoutSeconds, CancellationToken ct);
    }
}
