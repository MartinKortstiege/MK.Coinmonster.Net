using CryptoManager.Net.Signals;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net.Http.Json;
using System.Text.Json;

namespace CryptoManager.Net.Copytrading
{
    public class TelegramNotifier : ITelegramNotifier
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<TelegramNotifier> _logger;
        private readonly string? _botToken;
        private readonly string? _chatId;

        public TelegramNotifier(HttpClient httpClient, IConfiguration configuration, ILogger<TelegramNotifier> logger)
        {
            _httpClient = httpClient;
            _logger = logger;
            _botToken = TelegramSystemBotTokenResolver.Resolve(configuration);
            _chatId = configuration["Telegram:ChatId"];
        }

        public Task NotifyAsync(string message, CancellationToken ct = default)
            => string.IsNullOrEmpty(_chatId) ? Task.CompletedTask : SendAsync(message, _chatId, ct);

        public Task NotifyAsync(string message, string chatId, CancellationToken ct = default)
            => string.IsNullOrEmpty(chatId) ? Task.CompletedTask : SendAsync(message, chatId, ct);

        public Task NotifyAsync(string message, string chatId, string? topicId, CancellationToken ct = default)
            => string.IsNullOrEmpty(chatId) ? Task.CompletedTask : SendAsync(message, chatId, ct, topicId: topicId);

        public Task<(bool Success, string? Error)> SendTestMessageAsync(string chatId, CancellationToken ct = default)
            => string.IsNullOrEmpty(chatId)
                ? Task.FromResult<(bool, string?)>((false, "No chat id configured"))
                : SendAsync("✅ Test message from CryptoManager.Net - your Telegram notifications are working.", chatId, ct);

        public Task NotifyLinkAsync(string text, string url, string chatId, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(chatId))
                return Task.CompletedTask;

            var html = $"{System.Net.WebUtility.HtmlEncode(text)} <a href=\"{System.Net.WebUtility.HtmlEncode(url)}\">{System.Net.WebUtility.HtmlEncode(url)}</a>";
            return SendAsync(html, chatId, ct, parseMode: "HTML");
        }

        private async Task<(bool Success, string? Error)> SendAsync(string message, string chatId, CancellationToken ct, string? parseMode = null, string? topicId = null)
        {
            if (string.IsNullOrEmpty(_botToken))
                return (false, "Telegram bot token not configured on the server");

            try
            {
                // parse_mode/message_thread_id are omitted entirely (not sent as null) when unset, so every
                // existing plain-text/no-topic caller (Copytrading alerts, equity guard, ...) gets byte-for-
                // byte the same request body as before - only NotifyLinkAsync opts into HTML parsing, only a
                // caller that passes a topicId opts into thread routing.
                var payload = new Dictionary<string, object> { ["chat_id"] = chatId, ["text"] = message };
                if (parseMode != null)
                    payload["parse_mode"] = parseMode;
                if (!string.IsNullOrEmpty(topicId))
                {
                    // A non-numeric topicId used to silently fall through to "no thread routing" here - the
                    // message still sent successfully, just into the chat's default/General location instead
                    // of the intended topic, with nothing in the logs to explain why. Confirmed live: a
                    // CopyGroup.TelegramTopicId column had ended up holding the group's own Name instead of a
                    // numeric message_thread_id (likely typed into the wrong field), and every Close
                    // notification for that group silently landed in the main chat with no error anywhere.
                    if (long.TryParse(topicId, out var threadId))
                        payload["message_thread_id"] = threadId;
                    else
                        _logger.LogWarning("TelegramNotifier: topicId '{TopicId}' is not numeric - message_thread_id omitted, message will land in the chat's default location instead of the intended topic", topicId);
                }

                using var response = await _httpClient.PostAsJsonAsync(
                    $"https://api.telegram.org/bot{_botToken}/sendMessage",
                    payload,
                    ct);

                if (!response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsStringAsync(ct);
                    var description = TryExtractDescription(body);
                    _logger.LogWarning("TelegramNotifier: sendMessage failed with status {Status}: {Body}", response.StatusCode, body);
                    return (false, description ?? $"Telegram returned {(int)response.StatusCode} {response.StatusCode}");
                }

                return (true, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Alerting must never take down or block the trading pipeline it's reporting on.
                _logger.LogWarning(ex, "TelegramNotifier: failed to send message");
                return (false, ex.Message);
            }
        }

        public Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, CancellationToken ct = default)
            => NotifyWithPhotoAsync(photoUrl, caption, chatId, topicId: null, ct);

        public async Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, string? topicId, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(chatId) || string.IsNullOrEmpty(_botToken))
                return;

            try
            {
                var payload = new Dictionary<string, object> { ["chat_id"] = chatId, ["photo"] = photoUrl, ["caption"] = caption };
                if (!string.IsNullOrEmpty(topicId))
                {
                    // See SendAsync's identical guard for why this isn't just a silent TryParse - the exact
                    // symptom reported live for this specific method (Close notifications).
                    if (long.TryParse(topicId, out var threadId))
                        payload["message_thread_id"] = threadId;
                    else
                        _logger.LogWarning("TelegramNotifier: topicId '{TopicId}' is not numeric - message_thread_id omitted, photo message will land in the chat's default location instead of the intended topic", topicId);
                }

                using var response = await _httpClient.PostAsJsonAsync(
                    $"https://api.telegram.org/bot{_botToken}/sendPhoto",
                    payload,
                    ct);

                if (response.IsSuccessStatusCode)
                    return;

                var body = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("TelegramNotifier: sendPhoto failed with status {Status}: {Body} - falling back to text-only", response.StatusCode, body);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "TelegramNotifier: sendPhoto failed - falling back to text-only");
            }

            await SendAsync(caption, chatId, ct, topicId: topicId);
        }

        // Telegram's own error body shape: {"ok":false,"error_code":400,"description":"Bad Request: chat not found"}
        // - "description" is the only field worth surfacing to the user (error_code duplicates the HTTP status).
        private static string? TryExtractDescription(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.TryGetProperty("description", out var desc) ? desc.GetString() : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
