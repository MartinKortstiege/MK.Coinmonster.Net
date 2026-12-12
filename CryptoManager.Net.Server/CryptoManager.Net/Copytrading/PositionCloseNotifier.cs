using CryptoManager.Net.Database;
using CryptoManager.Net.Email;
using Microsoft.Extensions.Logging;
using System.Globalization;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>Sends the "DOGEUSDT wurde geschlossen / Gewinn: 10,23$ / 3%" position-closed notification via
    /// whichever channel(s) the user opted into on their Profile page (User.NotifyCloseEmail/NotifyCloseTelegram
    /// - both default off). ROI% is return-on-NOTIONAL (realizedPnl / (entryPrice * qty) * 100), not
    /// return-on-margin like FuturesController.Margin() - neither CopyTrade nor SignalTrade have a Leverage
    /// field to compute the latter. Best-effort/fire-and-forget, same as EquityGuardService.NotifyAsync - a
    /// notification failure must never affect the real trade bookkeeping that already happened before this
    /// is called.
    ///
    /// Extracted verbatim out of CopyTradeExecutor (Signal-Trading ST-4) so SignalTradeExecutor can reuse the
    /// exact same notification - same user toggles, same ROI basis - without duplicating it. Pure
    /// extract-method: behavior is unchanged, only the call site moved from a private method to an injected
    /// scoped service; the existing CopyCloseNotificationTests (Copytrading) still pass unmodified against
    /// this class, which is the proof nothing changed.</summary>
    public class PositionCloseNotifier
    {
        private static readonly CultureInfo _messageCulture = CultureInfo.GetCultureInfo("de-DE");

        private readonly TrackerContext _dbContext;
        private readonly IEmailSender _emailSender;
        private readonly ITelegramNotifier _telegramNotifier;
        private readonly ILogger<PositionCloseNotifier> _logger;

        public PositionCloseNotifier(TrackerContext dbContext, IEmailSender emailSender, ITelegramNotifier telegramNotifier, ILogger<PositionCloseNotifier> logger)
        {
            _dbContext = dbContext;
            _emailSender = emailSender;
            _telegramNotifier = telegramNotifier;
            _logger = logger;
        }

        /// <summary>topicId (Telegram-Themen feature, Copytrading only) routes the Telegram send into a
        /// specific Forum topic within the user's TelegramChatId - CopyTradeExecutor passes its
        /// CopyGroup.TelegramTopicId, SignalTradeExecutor passes nothing (null = today's unchanged behavior,
        /// Signal-Trading groups have no topic concept yet).</summary>
        public async Task NotifyAsync(int userId, string symbol, string baseAsset, decimal realizedPnl, decimal entryPrice, decimal qty, CancellationToken ct, string? topicId = null)
        {
            var user = await _dbContext.Users.FindAsync(new object[] { userId }, ct);
            if (user == null || (!user.NotifyCloseEmail && !user.NotifyCloseTelegram))
                return;

            var notional = entryPrice * qty;
            var roiPct = notional > 0 ? realizedPnl / notional * 100 : 0m;
            var pnlText = realizedPnl.ToString("N2", _messageCulture);
            var roiText = roiPct.ToString("N1", _messageCulture);

            // Well-known free/static icon set (github.com/spothq/cryptocurrency-icons), served via jsdelivr's
            // CDN so Telegram/the recipient's mail client fetch it directly - this app has no icon/blob
            // storage of its own. Coverage isn't guaranteed for every symbol this app supports, so both send
            // paths below degrade gracefully (broken email image / Telegram sendPhoto failure -> text-only).
            var iconUrl = $"https://cdn.jsdelivr.net/gh/spothq/cryptocurrency-icons@master/128/color/{baseAsset.ToLowerInvariant()}.png";

            if (user.NotifyCloseEmail)
            {
                try
                {
                    var html = $"<p><img src=\"{iconUrl}\" width=\"24\" height=\"24\" style=\"vertical-align:middle;margin-right:6px;\" alt=\"\" />{symbol} wurde geschlossen<br/>Gewinn: {pnlText}$ / {roiText}%</p>";
                    await _emailSender.SendAsync(user.Email, $"CoinMonster.Net - {symbol} geschlossen", html, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "PositionCloseNotifier: failed to send close-notification email to {Email}", user.Email);
                }
            }

            if (user.NotifyCloseTelegram && !string.IsNullOrEmpty(user.TelegramChatId))
            {
                try
                {
                    var caption = $"{symbol} wurde geschlossen\nGewinn: {pnlText}$ / {roiText}%";
                    await _telegramNotifier.NotifyWithPhotoAsync(iconUrl, caption, user.TelegramChatId, topicId, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "PositionCloseNotifier: failed to send close-notification Telegram message to user {UserId}", user.Id);
                }
            }
        }
    }
}
