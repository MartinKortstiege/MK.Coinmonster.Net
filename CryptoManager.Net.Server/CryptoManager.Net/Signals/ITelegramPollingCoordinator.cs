namespace CryptoManager.Net.Signals
{
    /// <summary>One flattened Telegram message/channel_post, ready for TelegramSignalSource's dedupe/
    /// freshness/journal logic - Text is message.text ?? message.caption (TG-2 AC #2's "Text + Caption
    /// extrahieren"). Date is Telegram's own Unix-seconds timestamp. ReplyToMessageId (TG-4) is the message_id
    /// this one natively replies to, if any - the highest-priority source for Signal.RefSourceRef (see
    /// TelegramSignalSource.HandleMessageAsync).</summary>
    public record TelegramFlatMessage(long ChatId, long MessageId, string? Text, long Date, bool IsChannelPost, long? ReplyToMessageId = null);

    /// <summary>Callback surface a TelegramSignalSource registers with ITelegramPollingCoordinator - see
    /// that interface's own doc comment for why this indirection exists (one shared poll loop per token,
    /// fan-out to N registered chat handlers).</summary>
    public interface ITelegramChatHandler
    {
        Task HandleMessageAsync(TelegramFlatMessage message, bool isEdit, CancellationToken ct);

        /// <summary>Called after every poll batch for this handler's token (success or failure) so each
        /// registered source can independently decide/write its own SignalSource.Status - the coordinator
        /// itself never touches the database (see TelegramPollingCoordinator's own doc comment).
        /// consecutiveFailures is only meaningful when success is false (0 otherwise). isHardAuthError
        /// distinguishes a 401/403 (token invalid/bot removed - Status=Error immediately) from a transient
        /// failure (Status=Degraded only once consecutiveFailures reaches 3, per TG-2 AC #5).</summary>
        Task OnPollHealthAsync(bool success, int consecutiveFailures, bool isHardAuthError, string? error, CancellationToken ct);
    }

    /// <summary>
    /// TG-2 AC #1: "EIN Poll-Loop je Bot-Token ... Fan-out nach ChatId". Multiple SignalSource rows can
    /// resolve to the same underlying bot token (every user who picks "SystemBot" mode shares the exact
    /// same system-wide token, see TelegramSystemBotTokenResolver) - polling getUpdates once per SOURCE
    /// instead of once per TOKEN would mean Telegram's own update queue gets raced/consumed inconsistently
    /// by several independent pollers sharing one token, each with no idea the others exist. This
    /// coordinator is the single owner of "how many getUpdates loops exist" - callers never see or manage a
    /// loop directly, only register/unregister a (token, chatId) interest.
    ///
    /// A confirmed non-issue, checked during this story: Copytrading.TelegramNotifier never calls getUpdates
    /// (only sendMessage/sendPhoto) - there is no existing poll loop to consolidate with.
    /// </summary>
    public interface ITelegramPollingCoordinator
    {
        /// <summary>Starts (or joins) the shared loop for `token`, registers `handler` to receive every
        /// message from `chatId` on that token. Returns an IDisposable - disposing it removes exactly this
        /// registration; the loop for a token stops once its last registration is removed.</summary>
        IDisposable RegisterChat(string token, long chatId, ITelegramChatHandler handler);
    }
}
