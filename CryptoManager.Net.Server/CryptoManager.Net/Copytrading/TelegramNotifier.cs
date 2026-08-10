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
            // Telegram:BotToken wins whenever explicitly configured (this is also how Azure's real value
            // arrives - the Bicep-managed Key-Vault-backed app setting "Telegram__BotToken" binds into
            // config automatically via the standard Section__Key convention, see infra/main.bicep).
            // CRYPTOMANAGER_TELEGRAM_DEV_APIKEY is only a fallback for when config has nothing - lets the
            // token live in a plain env var on the local Runtime machine instead. Fallback, not override:
            // an env var set on the machine must never silently outrank a value a caller (e.g. a test)
            // explicitly configured.
            _botToken = !string.IsNullOrEmpty(configuration["Telegram:BotToken"])
                ? configuration["Telegram:BotToken"]
                : Environment.GetEnvironmentVariable("CRYPTOMANAGER_TELEGRAM_DEV_APIKEY");
            _chatId = configuration["Telegram:ChatId"];
        }

        public Task NotifyAsync(string message, CancellationToken ct = default)
            => string.IsNullOrEmpty(_chatId) ? Task.CompletedTask : SendAsync(message, _chatId, ct);

        public Task NotifyAsync(string message, string chatId, CancellationToken ct = default)
            => string.IsNullOrEmpty(chatId) ? Task.CompletedTask : SendAsync(message, chatId, ct);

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

        private async Task<(bool Success, string? Error)> SendAsync(string message, string chatId, CancellationToken ct, string? parseMode = null)
        {
            if (string.IsNullOrEmpty(_botToken))
                return (false, "Telegram bot token not configured on the server");

            try
            {
                // parse_mode is omitted entirely (not sent as null) when unset, so every existing plain-text
                // caller (Copytrading alerts, equity guard, ...) gets byte-for-byte the same request body as
                // before - only NotifyLinkAsync opts into HTML parsing.
                object payload = parseMode == null
                    ? new { chat_id = chatId, text = message }
                    : new { chat_id = chatId, text = message, parse_mode = parseMode };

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

        public async Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(chatId) || string.IsNullOrEmpty(_botToken))
                return;

            try
            {
                using var response = await _httpClient.PostAsJsonAsync(
                    $"https://api.telegram.org/bot{_botToken}/sendPhoto",
                    new { chat_id = chatId, photo = photoUrl, caption },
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

            await SendAsync(caption, chatId, ct);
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
