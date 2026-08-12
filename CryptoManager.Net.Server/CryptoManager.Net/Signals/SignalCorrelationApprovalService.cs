using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace CryptoManager.Net.Signals
{
    /// <summary>Outcome of SignalCorrelationApprovalService.ResolveAsync/RejectAsync - mirrors
    /// SignalTradeExecutor.PendingApprovalActionResult's NotFound/AlreadyAnswered convention, plus
    /// InvalidCandidate for a SelectedSignalPositionId that isn't one of the stored candidates (or whose
    /// SignalPosition isn't open anymore).</summary>
    public enum CorrelationApprovalActionResult
    {
        Success,
        NotFound,
        AlreadyAnswered,
        InvalidCandidate
    }

    /// <summary>TG-4: resolves/rejects a SignalCorrelationPendingApproval (an ambiguous Close/PartialClose/
    /// ModifyTpSl correlation deferred for a human to pick the right candidate SignalPosition - see
    /// SignalEngineService.ProcessSignalAsync's Ambiguous branch). Scoped, resolved fresh per controller
    /// request - not a background service.
    ///
    /// ResolveAsync deliberately duplicates SignalEngineService.DispatchToLinksAsync's per-link fan-out loop
    /// (fresh scope + SignalTradeExecutor per link, each in its own try/catch) rather than exposing/reusing
    /// that private method - same "duplicate rather than couple the hot path" posture SignalTradeExecutor
    /// already applies to its three CopyTradeExecutor-derived helpers (PollForFillAsync/
    /// ResolveOrderPositionSideAsync/IsChildPositionStillOpenAsync). This is also a genuinely different
    /// trigger (a human's HTTP request, not the channel-consuming background loop), so keeping it fully
    /// self-contained avoids any risk of a future SignalEngineService refactor accidentally changing this
    /// human-triggered path's behavior too.</summary>
    public class SignalCorrelationApprovalService
    {
        private readonly TrackerContext _dbContext;
        private readonly ISignalJournal _journal;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<SignalCorrelationApprovalService> _logger;

        public SignalCorrelationApprovalService(TrackerContext dbContext, ISignalJournal journal, IServiceScopeFactory scopeFactory, ILogger<SignalCorrelationApprovalService> logger)
        {
            _dbContext = dbContext;
            _journal = journal;
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        /// <summary>Dispatches the frozen signal to every enabled SignalLink in the group against the chosen
        /// candidate SignalPosition - a Close signal also closes that position first, mirroring
        /// SignalEngineService.ProcessSignalAsync's own MatchedPosition handling.</summary>
        public async Task<CorrelationApprovalActionResult> ResolveAsync(int pendingId, int selectedSignalPositionId, CancellationToken ct)
        {
            var pending = await _dbContext.SignalCorrelationPendingApprovals.Include(x => x.SignalGroup).SingleOrDefaultAsync(x => x.Id == pendingId, ct);
            if (pending == null)
                return CorrelationApprovalActionResult.NotFound;
            if (pending.Answer != SignalCorrelationPendingApprovalAnswer.Pending)
                return CorrelationApprovalActionResult.AlreadyAnswered;

            var candidateIds = JsonSerializer.Deserialize<List<int>>(pending.CandidatePositionIdsJson) ?? [];
            if (!candidateIds.Contains(selectedSignalPositionId))
                return CorrelationApprovalActionResult.InvalidCandidate;

            var position = await _dbContext.SignalPositions.SingleOrDefaultAsync(x => x.Id == selectedSignalPositionId && x.Status == SignalPositionStatus.Open, ct);
            if (position == null)
                return CorrelationApprovalActionResult.InvalidCandidate;

            var signal = JsonSerializer.Deserialize<Signal>(pending.SignalJson)!;
            var effectiveSignal = signal.Symbol != null && signal.Side != null ? signal : signal with { Symbol = position.Symbol, Side = position.Side };

            pending.Answer = SignalCorrelationPendingApprovalAnswer.Resolved;
            pending.SelectedSignalPositionId = selectedSignalPositionId;
            pending.AnsweredAt = DateTime.UtcNow;

            if (effectiveSignal.Action == SignalAction.Close)
            {
                position.Status = SignalPositionStatus.Closed;
                position.ClosedAt = DateTime.UtcNow;
            }
            await _dbContext.SaveChangesAsync(ct);

            var group = pending.SignalGroup;
            await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.CorrelationApprovalResolved,
                before: null, after: new { PendingApprovalId = pending.Id, SelectedSignalPositionId = selectedSignalPositionId, position.Symbol, position.Side }, ct);

            var enabledLinkIds = await _dbContext.SignalLinks.Where(x => x.SignalGroupId == group.Id && x.Enabled).Select(x => x.Id).ToListAsync(ct);
            foreach (var linkId in enabledLinkIds)
            {
                using var scope = _scopeFactory.CreateScope();
                var executor = scope.ServiceProvider.GetRequiredService<SignalTradeExecutor>();
                try
                {
                    switch (effectiveSignal.Action)
                    {
                        case SignalAction.Close:
                            await executor.HandleCloseAsync(linkId, position.Id, effectiveSignal, ct);
                            break;
                        case SignalAction.PartialClose:
                            await executor.HandlePartialCloseAsync(linkId, position.Id, effectiveSignal, ct);
                            break;
                        case SignalAction.ModifyTpSl:
                            await executor.HandleModifyTpSlAsync(linkId, position.Id, effectiveSignal, ct);
                            break;
                        // Open never reaches an ambiguous correlation - SignalCorrelator.Correlate always
                        // returns NewPosition for it, never Ambiguous.
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SignalCorrelationApprovalService: link {LinkId} failed processing resolved correlation {PendingApprovalId}", linkId, pending.Id);
                }
            }

            return CorrelationApprovalActionResult.Success;
        }

        /// <summary>A human dismissed the ambiguity outright - never touches any SignalPosition/exchange,
        /// mirrors SignalTradeExecutor.RejectPendingApprovalAsync's own "plain DB write, nothing to undo"
        /// shape.</summary>
        public async Task<CorrelationApprovalActionResult> RejectAsync(int pendingId, CancellationToken ct)
        {
            var pending = await _dbContext.SignalCorrelationPendingApprovals.Include(x => x.SignalGroup).SingleOrDefaultAsync(x => x.Id == pendingId, ct);
            if (pending == null)
                return CorrelationApprovalActionResult.NotFound;
            if (pending.Answer != SignalCorrelationPendingApprovalAnswer.Pending)
                return CorrelationApprovalActionResult.AlreadyAnswered;

            pending.Answer = SignalCorrelationPendingApprovalAnswer.Rejected;
            pending.AnsweredAt = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync(ct);

            var group = pending.SignalGroup;
            await _journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Info, SignalJournalEventType.CorrelationApprovalRejected,
                before: null, after: new { PendingApprovalId = pending.Id }, ct);

            return CorrelationApprovalActionResult.Success;
        }
    }
}
