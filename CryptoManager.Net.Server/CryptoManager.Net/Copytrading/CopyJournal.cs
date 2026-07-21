using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CryptoManager.Net.Copytrading
{
    public class CopyJournal : ICopyJournal
    {
        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly TrackerContext _dbContext;

        public CopyJournal(TrackerContext dbContext)
        {
            _dbContext = dbContext;
        }

        public async Task LogAsync(int userId, int copyGroupId, int? copyTradeId, CopyJournalLevel level, CopyJournalEventType eventType, object? before, object? after, CancellationToken ct = default)
        {
            var entry = new CopyJournalEntry
            {
                UserId = userId,
                CopyGroupId = copyGroupId,
                CopyTradeId = copyTradeId,
                Timestamp = DateTime.UtcNow,
                Level = level,
                EventType = eventType,
                MessageJson = JsonSerializer.Serialize(new { Before = before, After = after }, _jsonOptions)
            };

            _dbContext.CopyJournalEntries.Add(entry);
            await _dbContext.SaveChangesAsync(ct);
        }
    }
}
