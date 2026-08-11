using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CryptoManager.Net.Signals
{
    public class SignalJournal : ISignalJournal
    {
        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly TrackerContext _dbContext;

        public SignalJournal(TrackerContext dbContext)
        {
            _dbContext = dbContext;
        }

        public async Task LogAsync(int userId, int? signalSourceId, int? signalGroupId, SignalJournalLevel level, SignalJournalEventType eventType, object? before, object? after, CancellationToken ct = default, int? signalTradeId = null)
        {
            var entry = new SignalJournalEntry
            {
                UserId = userId,
                SignalSourceId = signalSourceId,
                SignalGroupId = signalGroupId,
                SignalTradeId = signalTradeId,
                Timestamp = DateTime.UtcNow,
                Level = level,
                EventType = eventType,
                MessageJson = JsonSerializer.Serialize(new { Before = before, After = after }, _jsonOptions)
            };

            _dbContext.SignalJournalEntries.Add(entry);
            await _dbContext.SaveChangesAsync(ct);
        }
    }
}
