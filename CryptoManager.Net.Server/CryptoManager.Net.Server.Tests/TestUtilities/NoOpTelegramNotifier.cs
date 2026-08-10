using CryptoManager.Net.Copytrading;

namespace CryptoManager.Net.Server.Tests.TestUtilities
{
    /// <summary>Shared no-op ITelegramNotifier for tests that construct CopyTradeExecutor (or anything else
    /// that now requires an ITelegramNotifier) but don't care about notification delivery - avoids
    /// duplicating a trivial fake in every one of those test files, and (unlike constructing the real
    /// TelegramNotifier) never risks an actual outbound Telegram call even if a dev's local machine happens
    /// to have CRYPTOMANAGER_TELEGRAM_DEV_APIKEY set.</summary>
    public class NoOpTelegramNotifier : ITelegramNotifier
    {
        public Task NotifyAsync(string message, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyAsync(string message, string chatId, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyLinkAsync(string text, string url, string chatId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<(bool Success, string? Error)> SendTestMessageAsync(string chatId, CancellationToken ct = default) => Task.FromResult<(bool, string?)>((true, null));
        public Task NotifyWithPhotoAsync(string photoUrl, string caption, string chatId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
