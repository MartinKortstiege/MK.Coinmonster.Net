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
            _botToken = configuration["Telegram:BotToken"];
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
