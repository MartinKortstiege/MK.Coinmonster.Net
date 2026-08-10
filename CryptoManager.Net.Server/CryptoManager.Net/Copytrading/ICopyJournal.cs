using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>Append-only writer for CopyJournalEntry. Used by CopyController now and later by the copy engine.</summary>
    public interface ICopyJournal
    {
        Task LogAsync(int userId, int copyGroupId, int? copyTradeId, CopyJournalLevel level, CopyJournalEventType eventType, object? before, object? after, CancellationToken ct = default);
    }
}
