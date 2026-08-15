using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Signals
{
    /// <summary>
    /// TG-2/TG-3: the real running Telegram ingest instance for one SignalSource row. Registers itself with
    /// the shared ITelegramPollingCoordinator (one loop per bot token, this class only ever sees messages for
    /// its own configured ChatId - see that interface's doc comment) and, for each message:
    ///
    /// 1. Edits (isEdit=true) always just journal Edited and return - never deduped (see the TG-2 plan's
    ///    Design-Entscheidung #3: Telegram reuses the original message_id for an edit, so a SourceRef dedupe
    ///    check would wrongly treat it as "already processed" and swallow it), never trigger an automatic
    ///    action.
    /// 2. Stale (older than the source's configured freshness window) journal StaleSignal and stop - no
    ///    dedupe bookkeeping needed (the coordinator's persisted offset already guarantees this exact
    ///    Telegram update is never redelivered).
    /// 3. Otherwise: TelegramSignalParser.TryParse against this source's enabled TelegramParseTemplates
    ///    (loaded fresh per message - a saved-but-not-restarted-source picks up template edits immediately).
    ///    A match becomes a real Signal handed straight to SignalIngestGate.TryIngestAsync, which owns its
    ///    own dedupe/journal/publish (see the TG-3 plan's Design-Entscheidung #5) - no match falls back to the
    ///    TG-2 behavior: dedupe via ProcessedSignalEvents (SignalSourceId, "{ChatId}:{MessageId}") written
    ///    directly here, then journal Unparsed with the raw text.
    /// </summary>
    public class TelegramSignalSource : ISignalSource, ITelegramChatHandler
    {
        public int SignalSourceId { get; }

        private readonly int _userId;
        private readonly int _signalSourceId;
        private readonly long _chatId;
        private readonly string _token;
        private readonly TimeSpan _freshnessWindow;
        private readonly TelegramNormalizationRules _normalizationRules;
        private readonly ITelegramPollingCoordinator _coordinator;
        private readonly ITelegramBotApiClient _apiClient;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<TelegramSignalSource> _logger;

        private IDisposable? _registration;

        public TelegramSignalSource(
            int signalSourceId, int userId, long chatId, string token, TimeSpan freshnessWindow, TelegramNormalizationRules normalizationRules,
            ITelegramPollingCoordinator coordinator, ITelegramBotApiClient apiClient, IServiceScopeFactory scopeFactory, ILogger<TelegramSignalSource> logger)
        {
            SignalSourceId = signalSourceId;
            _userId = userId;
            _signalSourceId = signalSourceId;
            _chatId = chatId;
            _token = token;
            _freshnessWindow = freshnessWindow;
            _normalizationRules = normalizationRules;
            _coordinator = coordinator;
            _apiClient = apiClient;
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        /// <summary>Fast fail on a bad token before ever registering with the shared loop (TG-2 AC #5's
        /// startup-time half of "Token ungültig/Bot entfernt ⇒ Status Error") - the ongoing/runtime half is
        /// OnPollHealthAsync, called by the coordinator after every poll batch for as long as this source
        /// stays registered.</summary>
        public async Task<(bool Success, string? Error)> StartAsync(CancellationToken ct)
        {
            var me = await _apiClient.GetMeAsync(_token, ct);
            if (!me.Success)
                return (false, $"Bot token invalid: {me.Error}");

            _registration = _coordinator.RegisterChat(_token, _chatId, this);
            return (true, null);
        }

        public Task StopAsync()
        {
            _registration?.Dispose();
            _registration = null;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            _registration?.Dispose();
            _registration = null;
            return ValueTask.CompletedTask;
        }

        public async Task HandleMessageAsync(TelegramFlatMessage message, bool isEdit, CancellationToken ct)
        {
            var sourceRef = $"{message.ChatId}:{message.MessageId}";
            var after = new { message.ChatId, message.MessageId, message.Text, message.IsChannelPost };

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TrackerContext>();
            var journal = scope.ServiceProvider.GetRequiredService<ISignalJournal>();

            if (isEdit)
            {
                await journal.LogAsync(_userId, _signalSourceId, null, SignalJournalLevel.Info, SignalJournalEventType.Edited, before: null, after, ct);
                return;
            }

            var messageTime = DateTimeOffset.FromUnixTimeSeconds(message.Date).UtcDateTime;
            if (messageTime < DateTime.UtcNow - _freshnessWindow)
            {
                await journal.LogAsync(_userId, _signalSourceId, null, SignalJournalLevel.Warning, SignalJournalEventType.StaleSignal, before: null, after, ct);
                return;
            }

            var alreadyProcessed = await db.ProcessedSignalEvents.AnyAsync(x => x.SignalSourceId == _signalSourceId && x.SourceRef == sourceRef, ct);
            if (alreadyProcessed)
                return;

            var templateRows = await db.TelegramParseTemplates
                .Where(x => x.SignalSourceId == _signalSourceId && x.Enabled)
                .OrderBy(x => x.Order)
                .AsNoTracking()
                .ToListAsync(ct);
            var templates = templateRows
                .Select(x => new TelegramTemplateDefinition(x.Name, x.Pattern, Enum.Parse<SignalAction>(x.Action), x.Enabled, x.Order))
                .ToList();

            var parseResult = TelegramSignalParser.TryParse(message.Text ?? "", templates, _normalizationRules);
            if (!parseResult.Matched && _normalizationRules.KeywordFallbackEnabled)
                parseResult = TelegramSignalParser.TryKeywordFallback(message.Text ?? "", _normalizationRules);

            if (parseResult.Matched)
            {
                // TG-4: a native Telegram reply is the highest-priority correlation reference - it wins over
                // a template-parsed {ref} placeholder. Set unconditionally, even if the replied-to message
                // was never itself a resolved signal (ProcessedSignalEvents isn't consulted here) -
                // SignalCorrelator already turns a non-matching RefSourceRef into a clean NoMatch.
                var replyRef = message.ReplyToMessageId != null ? $"{message.ChatId}:{message.ReplyToMessageId}" : null;
                var signal = new Signal
                {
                    SignalSourceId = _signalSourceId,
                    SourceRef = sourceRef,
                    RefSourceRef = replyRef ?? parseResult.Ref,
                    Action = parseResult.Action!.Value,
                    Symbol = parseResult.Symbol,
                    Side = parseResult.Side,
                    EntryPrice = parseResult.Entry,
                    TpPrice = parseResult.Tp,
                    SlPrice = parseResult.Sl,
                    Leverage = parseResult.Leverage,
                    QtySpec = parseResult.Qty ?? new QtySpec(QtySpecMode.Unspecified, null),
                    RawPayload = message.Text ?? "",
                    ParseConfidence = parseResult.Confidence
                };

                var ingestGate = scope.ServiceProvider.GetRequiredService<SignalIngestGate>();
                await ingestGate.TryIngestAsync(_userId, signal, ct);
            }
            else
            {
                db.ProcessedSignalEvents.Add(new ProcessedSignalEvent { SignalSourceId = _signalSourceId, SourceRef = sourceRef, ProcessedAt = DateTime.UtcNow });
                await db.SaveChangesAsync(ct);

                await journal.LogAsync(_userId, _signalSourceId, null, SignalJournalLevel.Info, SignalJournalEventType.Unparsed, before: null, after, ct);
            }

            var tracked = await db.SignalSources.SingleOrDefaultAsync(x => x.Id == _signalSourceId, ct);
            if (tracked != null)
            {
                tracked.LastActivityAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
        }

        public async Task OnPollHealthAsync(bool success, int consecutiveFailures, bool isHardAuthError, string? error, CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TrackerContext>();
            var journal = scope.ServiceProvider.GetRequiredService<ISignalJournal>();

            var source = await db.SignalSources.SingleOrDefaultAsync(x => x.Id == _signalSourceId, ct);
            if (source == null)
                return; // deleted while still registered - StopAsync will catch up on the next reconcile

            if (isHardAuthError)
            {
                if (source.Status != SignalSourceStatus.Error || source.LastError != error)
                {
                    source.Status = SignalSourceStatus.Error;
                    source.LastError = error;
                    await db.SaveChangesAsync(ct);
                    _logger.LogWarning("TelegramSignalSource {Id}: hard auth failure, Status=Error: {Error}", _signalSourceId, error);
                }
                return;
            }

            if (!success && consecutiveFailures >= 3)
            {
                if (source.Status != SignalSourceStatus.Degraded)
                {
                    source.Status = SignalSourceStatus.Degraded;
                    source.LastError = error;
                    await db.SaveChangesAsync(ct);
                    await journal.LogAsync(_userId, _signalSourceId, null, SignalJournalLevel.Warning, SignalJournalEventType.SourcePollDegraded,
                        before: null, after: new { ConsecutiveFailures = consecutiveFailures, Error = error }, ct);
                }
                return;
            }

            if (success && source.Status != SignalSourceStatus.Ok)
            {
                source.Status = SignalSourceStatus.Ok;
                source.LastError = null;
                await db.SaveChangesAsync(ct);
                await journal.LogAsync(_userId, _signalSourceId, null, SignalJournalLevel.Info, SignalJournalEventType.SourcePollRecovered, before: null, after: null, ct);
            }
        }
    }
}
