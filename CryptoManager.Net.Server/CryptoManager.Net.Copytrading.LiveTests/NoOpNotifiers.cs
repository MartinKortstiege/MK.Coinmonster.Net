using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Email;

namespace CryptoManager.Net.Copytrading.LiveTests
{
    /// <summary>No-op IEmailSender/ITelegramNotifier for CopytradingLiveFixture's DI container -
    /// CopyTradeExecutor now requires both, but this fixture drives real exchange order flow, not
    /// notifications, and must never risk an accidental real Telegram send even if the dev's local machine
    /// happens to have CRYPTOMANAGER_TELEGRAM_DEV_APIKEY set.</summary>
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
