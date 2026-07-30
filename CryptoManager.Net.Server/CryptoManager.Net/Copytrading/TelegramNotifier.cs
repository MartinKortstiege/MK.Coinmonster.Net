using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net.Http.Json;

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

        private async Task SendAsync(string message, string chatId, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(_botToken))
                return;

            try
            {
                using var response = await _httpClient.PostAsJsonAsync(
                    $"https://api.telegram.org/bot{_botToken}/sendMessage",
                    new { chat_id = chatId, text = message },
                    ct);

                if (!response.IsSuccessStatusCode)
                    _logger.LogWarning("TelegramNotifier: sendMessage failed with status {Status}", response.StatusCode);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Alerting must never take down or block the trading pipeline it's reporting on.
                _logger.LogWarning(ex, "TelegramNotifier: failed to send message");
            }
        }
    }
}
