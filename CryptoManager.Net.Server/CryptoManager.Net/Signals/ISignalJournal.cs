using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Signals
{
    /// <summary>Append-only writer for SignalJournalEntry - mirrors ICopyJournal's role for CopyJournalEntry.</summary>
    public interface ISignalJournal
    {
        Task LogAsync(int userId, int? signalSourceId, int? signalGroupId, SignalJournalLevel level, SignalJournalEventType eventType, object? before, object? after, CancellationToken ct = default, int? signalTradeId = null);
    }
}
