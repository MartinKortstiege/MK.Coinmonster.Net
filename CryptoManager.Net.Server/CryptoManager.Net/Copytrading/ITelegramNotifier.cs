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

        /// <summary>Same as NotifyAsync(message, chatId, ct), but routes into a specific Telegram "topic"
        /// (message_thread_id) within chatId when chatId is a Forum-mode supergroup - e.g.
        /// User.TelegramAlertsTopicId/CopyGroup.TelegramTopicId. Null/empty topicId behaves exactly like the
        /// overload above (message goes to the chat's default/General thread). Default-interface-method body
        /// (falls back to the topic-less overload) so every existing ITelegramNotifier implementation/fake in
        /// the codebase keeps compiling unchanged - only TelegramNotifier itself, and any test fake that
        /// specifically wants to assert on topic routing, need to override it.</summary>
        Task NotifyAsync(string message, string chatId, string? topicId, CancellationToken ct = default)
            => NotifyAsync(message, chatId, ct);

        /// <summary>Same destination/delivery as NotifyAsync(message, chatId, ...), but the url is sent as an
        /// explicit HTML hyperlink (Telegram parse_mode=HTML) instead of relying on Telegram's own best-effort
        /// auto-link detection of bare URLs in plain text - confirmed live: that detection is unreliable for
        /// an IP-literal host with a non-standard port (the Runtime deployment's own password-reset links),
        /// rendering as inert plain text instead of a clickable link. text is the message shown before the
        /// link, url is HTML-escaped and used verbatim as both the link's target and its display text.</summary>
        Task NotifyLinkAsync(string text, string url, string chatId, CancellationToken ct = default);

        /// <summary>Same delivery path as NotifyAsync(message, chatId, ...), but surfaces whether it actually
        /// succeeded (and Telegram's own error description, e.g. "Bad Request: chat not found", when it
        /// didn't) - used by the Profile page's "Send test message" button, where the whole point is telling
        /// the user WHY their configured chat id/bot token doesn't work, unlike every other NotifyAsync
        /// caller (fire-and-forget alerting) which never checks.</summary>
        Task<(bool Success, string? Error)> SendTestMessageAsync(string chatId, CancellationToken ct = default);

        /// <summary>Sends photoUrl (a public image URL - Telegram fetches it server-side, nothing is
        /// downloaded/uploaded by this app) as a photo message with caption as its caption. Falls back to a
        /// plain NotifyAsync(caption, chatId, ...) text message if the photo send fails for any reason (e.g.
        /// no icon published for that symbol, transient network error) - the caption text must always get
        /// through even when the icon can't, same fire-and-forget contract as every other NotifyAsync
        /// overload. No-op if chatId is empty.</summary>
        Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, CancellationToken ct = default);

        /// <summary>Same as NotifyWithPhotoAsync(photoUrl, caption, chatId, ct), but routes into a specific
        /// Telegram topic within chatId - see NotifyAsync(message, chatId, topicId, ct)'s own doc comment on
        /// why this is a default-interface-method (falls back to the topic-less overload).</summary>
        Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, string? topicId, CancellationToken ct = default)
            => NotifyWithPhotoAsync(photoUrl, caption, chatId, ct);
    }
}
