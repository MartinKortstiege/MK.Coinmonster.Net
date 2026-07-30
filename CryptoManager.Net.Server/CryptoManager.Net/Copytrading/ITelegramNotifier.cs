namespace CryptoManager.Net.Copytrading
{
    /// <summary>Best-effort alert sender. No-op (and never throws) when Telegram:BotToken/Telegram:ChatId
    /// aren't configured, so it's safe to call unconditionally from anywhere - dev/tests included.</summary>
    public interface ITelegramNotifier
    {
        /// <summary>Sends to the fixed admin chat configured via Telegram:ChatId (Copytrading alerts).</summary>
        Task NotifyAsync(string message, CancellationToken ct = default);

        /// <summary>Sends to an arbitrary chat id (e.g. a user's own linked Telegram chat for password-reset
        /// delivery) - still uses the shared Telegram:BotToken, just a different destination than the fixed
        /// admin chat. No-op if chatId is empty, same as the admin overload no-ops when unconfigured.</summary>
        Task NotifyAsync(string message, string chatId, CancellationToken ct = default);
    }
}
