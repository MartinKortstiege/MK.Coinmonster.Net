using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Email;

namespace CryptoManager.Net.Signals.LiveTests
{
    /// <summary>No-op IEmailSender/ITelegramNotifier for these live tests' DI container -
    /// SignalTradeExecutor requires both, but this suite drives real exchange order flow, not notifications,
    /// and must never risk an accidental real Telegram send even if the dev's local machine happens to have
    /// CRYPTOMANAGER_TELEGRAM_DEV_APIKEY set. Duplicated from CryptoManager.Net.Copytrading.LiveTests's own
    /// NoOpNotifiers.cs - see SignalLiveTestConfig's doc comment for why this project stays standalone.</summary>
    internal class NoOpEmailSender : IEmailSender
    {
        public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default) => Task.CompletedTask;
    }

    internal class NoOpTelegramNotifier : ITelegramNotifier
    {
        public Task NotifyAsync(string message, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyAsync(string message, string chatId, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyLinkAsync(string text, string url, string chatId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<(bool Success, string? Error)> SendTestMessageAsync(string chatId, CancellationToken ct = default) => Task.FromResult<(bool, string?)>((true, null));
        public Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
