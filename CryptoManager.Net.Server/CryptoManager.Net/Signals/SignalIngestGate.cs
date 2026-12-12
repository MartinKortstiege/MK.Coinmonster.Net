using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Signals
{
    /// <summary>Single entry point every ISignalSource (Manual now, Telegram/TradingView later) funnels a
    /// normalized Signal through before it ever reaches the channel - the idempotency gate named in ST-2
    /// (check ProcessedSignalEvents first, discard silently-but-journaled on a repeat, otherwise record +
    /// journal + publish). Centralized here instead of duplicated per source, since every source needs
    /// exactly this same sequence.</summary>
    public class SignalIngestGate
    {
        private readonly TrackerContext _dbContext;
        private readonly IPublishOutput<Signal> _publishOutput;
        private readonly ISignalJournal _journal;

        public SignalIngestGate(TrackerContext dbContext, IPublishOutput<Signal> publishOutput, ISignalJournal journal)
        {
            _dbContext = dbContext;
            _publishOutput = publishOutput;
            _journal = journal;
        }

        /// <summary>Returns false when the signal was discarded as a duplicate (still journaled at Debug
        /// level) - true once it's durably recorded in ProcessedSignalEvents and published to the channel.</summary>
        public async Task<bool> TryIngestAsync(int userId, Signal signal, CancellationToken ct = default)
        {
            var alreadyProcessed = await _dbContext.ProcessedSignalEvents
                .AnyAsync(x => x.SignalSourceId == signal.SignalSourceId && x.SourceRef == signal.SourceRef, ct);
            if (alreadyProcessed)
            {
                await _journal.LogAsync(userId, signal.SignalSourceId, null, SignalJournalLevel.Debug, SignalJournalEventType.Duplicate,
                    before: null, after: new { signal.SourceRef, signal.Action, signal.Symbol }, ct);
                return false;
            }

            _dbContext.ProcessedSignalEvents.Add(new ProcessedSignalEvent
            {
                SignalSourceId = signal.SignalSourceId,
                SourceRef = signal.SourceRef,
                ProcessedAt = DateTime.UtcNow
            });
            await _dbContext.SaveChangesAsync(ct);

            await _journal.LogAsync(userId, signal.SignalSourceId, null, SignalJournalLevel.Info, SignalJournalEventType.Received,
                before: null, after: new { signal.SourceRef, signal.RefSourceRef, signal.Action, signal.Symbol, signal.Side, signal.QtySpec, signal.RawPayload }, ct);

            await _publishOutput.PublishAsync(new PublishItem<Signal>(signal.Symbol) { Data = [signal] });
            return true;
        }
    }
}
