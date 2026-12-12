using Microsoft.Extensions.Configuration;

namespace CryptoManager.Net.Signals
{
    /// <summary>Resolves the single system-wide Telegram bot token - extracted from
    /// Copytrading.TelegramNotifier's own constructor logic (both that class and TG-1's "SystemBot" mode
    /// need the exact same resolution, so it's shared here rather than duplicated).</summary>
    public static class TelegramSystemBotTokenResolver
    {
        /// <summary>Telegram:BotToken wins whenever explicitly configured (this is also how Azure's real
        /// value arrives - the Bicep-managed Key-Vault-backed app setting "Telegram__BotToken" binds into
        /// config automatically via the standard Section__Key convention). CRYPTOMANAGER_TELEGRAM_DEV_APIKEY
        /// is only a fallback for when config has nothing - lets the token live in a plain env var on the
        /// local Runtime machine instead. Fallback, not override: an env var set on the machine must never
        /// silently outrank a value a caller (e.g. a test) explicitly configured.</summary>
        public static string? Resolve(IConfiguration configuration)
            => !string.IsNullOrEmpty(configuration["Telegram:BotToken"])
                ? configuration["Telegram:BotToken"]
                : Environment.GetEnvironmentVariable("CRYPTOMANAGER_TELEGRAM_DEV_APIKEY");
    }
}
