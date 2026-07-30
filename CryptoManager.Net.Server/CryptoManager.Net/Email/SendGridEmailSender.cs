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
            // SENDGRID_APIKEY takes precedence over Email:SendGridApiKey - lets the key live in a plain
            // env var (e.g. on the local Runtime machine) without needing the ASP.NET Core
            // Section__Key double-underscore naming (IConfiguration's env var provider would otherwise
            // need "Email__SendGridApiKey" to bind to "Email:SendGridApiKey"). In Azure, the Bicep-managed
            // Key-Vault-backed app setting is named "Email__SendGridApiKey" and binds via the normal path
            // instead - see infra/main.bicep.
            _apiKey = Environment.GetEnvironmentVariable("SENDGRID_APIKEY") is { Length: > 0 } envKey
                ? envKey
                : configuration["Email:SendGridApiKey"];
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
