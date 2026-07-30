using SendGrid;
using SendGrid.Helpers.Mail;

namespace CryptoManager.Net.Email
{
    public class SendGridEmailSender : IEmailSender
    {
        private readonly ILogger<SendGridEmailSender> _logger;
        private readonly string? _apiKey;
        private readonly string _fromAddress;
        private readonly string _fromName;

        public SendGridEmailSender(IConfiguration configuration, ILogger<SendGridEmailSender> logger)
        {
            _logger = logger;
            // Email:SendGridApiKey wins whenever explicitly configured (this is also how Azure's real
            // value arrives - the Bicep-managed Key-Vault-backed app setting "Email__SendGridApiKey" binds
            // into config automatically via the standard Section__Key convention, see infra/main.bicep).
            // SENDGRID_APIKEY is only a fallback for when config has nothing - lets the key live in a
            // plain env var on the local Runtime machine instead. Fallback, not override: an env var set
            // on the machine must never silently outrank a value a caller (e.g. a test) explicitly
            // configured.
            _apiKey = !string.IsNullOrEmpty(configuration["Email:SendGridApiKey"])
                ? configuration["Email:SendGridApiKey"]
                : Environment.GetEnvironmentVariable("SENDGRID_APIKEY");
            _fromAddress = configuration["Email:FromAddress"] ?? "noreply@cryptomanager.net";
            _fromName = configuration["Email:FromName"] ?? "CryptoManager.Net";
        }

        public async Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(_apiKey))
            {
                // No-op, mirroring TelegramNotifier's pattern - but unlike alerts, a confirmation/reset
                // email that silently vanishes leaves the user stuck, so the link itself is logged here
                // to let a developer complete the flow manually without needing real SendGrid credentials.
                _logger.LogWarning("SendGridEmailSender: Email:SendGridApiKey not configured, not sending. To {ToEmail}, subject '{Subject}':\n{Body}", toEmail, subject, htmlBody);
                return;
            }

            var client = new SendGridClient(_apiKey);
            var message = MailHelper.CreateSingleEmail(
                new EmailAddress(_fromAddress, _fromName),
                new EmailAddress(toEmail),
                subject,
                plainTextContent: null,
                htmlContent: htmlBody);

            var response = await client.SendEmailAsync(message, ct);
            if ((int)response.StatusCode >= 300)
            {
                var body = await response.Body.ReadAsStringAsync(ct);
                throw new InvalidOperationException($"SendGrid returned {(int)response.StatusCode}: {body}");
            }
        }
    }
}
