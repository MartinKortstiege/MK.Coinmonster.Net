using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>Persisted getUpdates offset for one Telegram bot token (TG-2) - keyed by a SHA-256 hash of
    /// the token, never the token itself (the only place the real token lives is encrypted inside
    /// SignalSource.ConfigJson, see SignalSourceConfigProtector). One row per distinct token actually in use,
    /// shared by every SignalSource that resolves to it (SystemBot mode, or several sources happening to use
    /// the same OwnBot token) - see TelegramPollingCoordinator's own doc comment for why the poll loop itself
    /// is one-per-token, not one-per-source.</summary>
    [Index(nameof(TokenHash), IsUnique = true)]
    public class TelegramPollState
    {
        public int Id { get; set; }
        public string TokenHash { get; set; } = string.Empty;
        public long? LastUpdateId { get; set; }
        public DateTime UpdatedAt { get; set; }
    }
}
