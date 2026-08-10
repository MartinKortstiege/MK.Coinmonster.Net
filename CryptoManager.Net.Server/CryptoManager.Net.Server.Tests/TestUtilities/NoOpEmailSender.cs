using CryptoManager.Net.Email;

namespace CryptoManager.Net.Server.Tests.TestUtilities
{
    /// <summary>Shared no-op IEmailSender for tests that construct CopyTradeExecutor (or anything else that
    /// now requires an IEmailSender) but don't care about notification delivery - avoids duplicating a
    /// trivial fake in every one of those test files.</summary>
    public class NoOpEmailSender : IEmailSender
    {
        public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default) => Task.CompletedTask;
    }
}
