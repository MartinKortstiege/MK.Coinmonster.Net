using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Models;
using System.Text.Json;

namespace CryptoManager.Net.Signals
{
    /// <summary>Wraps ISignalJournal to best-effort forward Warning/Error entries to Telegram - mirrors
    /// CopyJournalTelegramDecorator exactly, reusing the existing ITelegramNotifier (admin chat) rather than
    /// building a new notification path. The underlying journal write always happens first and is never
    /// skipped or delayed by a Telegram failure.</summary>
    public class SignalJournalTelegramDecorator : ISignalJournal
    {
        private readonly ISignalJournal _inner;
        private readonly ITelegramNotifier _telegram;

        public SignalJournalTelegramDecorator(ISignalJournal inner, ITelegramNotifier telegram)
        {
            _inner = inner;
            _telegram = telegram;
        }

        public async Task LogAsync(int userId, int? signalSourceId, int? signalGroupId, SignalJournalLevel level, SignalJournalEventType eventType, object? before, object? after, CancellationToken ct = default, int? signalTradeId = null)
        {
            await _inner.LogAsync(userId, signalSourceId, signalGroupId, level, eventType, before, after, ct, signalTradeId);

            if (level < SignalJournalLevel.Warning)
                return;

            var icon = level == SignalJournalLevel.Error ? "\U0001F534" : "\U0001F7E1";
            var afterJson = after == null ? "" : JsonSerializer.Serialize(after);
            await _telegram.NotifyAsync($"{icon} Signal-Trading [{level}] Source {signalSourceId}: {eventType}\n{afterJson}", ct);
        }
    }
}
