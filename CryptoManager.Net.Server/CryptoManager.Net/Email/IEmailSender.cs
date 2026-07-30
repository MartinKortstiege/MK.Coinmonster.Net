namespace CryptoManager.Net.Email
{
    /// <summary>Sends transactional emails (registration confirmation, password reset). Unlike
    /// ITelegramNotifier's alerts, these are not best-effort - the caller needs to know if sending failed
    /// so it can surface that instead of leaving a user stuck with no way to confirm/reset.</summary>
    public interface IEmailSender
    {
        Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default);
    }
}
