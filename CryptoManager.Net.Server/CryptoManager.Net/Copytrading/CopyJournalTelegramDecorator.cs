using CryptoManager.Net.Database.Models;
using System.Text.Json;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>Wraps ICopyJournal to best-effort forward Warning/Error entries to Telegram. The underlying
    /// journal write always happens first and is never skipped or delayed by a Telegram failure - alerting
    /// is a side effect of journaling, not a precondition for it.</summary>
    public class CopyJournalTelegramDecorator : ICopyJournal
    {
        private readonly ICopyJournal _inner;
        private readonly ITelegramNotifier _telegram;

        public CopyJournalTelegramDecorator(ICopyJournal inner, ITelegramNotifier telegram)
        {
            _inner = inner;
            _telegram = telegram;
        }

        public async Task LogAsync(int userId, int copyGroupId, int? copyTradeId, CopyJournalLevel level, CopyJournalEventType eventType, object? before, object? after, CancellationToken ct = default)
        {
            await _inner.LogAsync(userId, copyGroupId, copyTradeId, level, eventType, before, after, ct);

            if (level < CopyJournalLevel.Warning)
                return;

            var icon = level == CopyJournalLevel.Error ? "\U0001F534" : "\U0001F7E1";
            var afterJson = after == null ? "" : JsonSerializer.Serialize(after);
            await _telegram.NotifyAsync($"{icon} Copytrading [{level}] Group {copyGroupId}: {eventType}\n{afterJson}", ct);
        }
    }
}
