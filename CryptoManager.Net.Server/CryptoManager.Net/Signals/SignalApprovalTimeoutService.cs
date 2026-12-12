using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Signals
{
    /// <summary>
    /// ST-5 approval-mode timeout monitor - ticks once a minute (per acceptance criteria) and expires every
    /// SignalPendingApproval still Answer=Pending past its ExpiresAt, marking the matching SignalTrade
    /// Rejected the same terminal shape SignalTradeExecutor.RejectPendingApprovalAsync produces for an
    /// explicit human Reject (RejectReasonCode distinguishes the two: ApprovalExpired vs ApprovalRejected).
    /// Kept as its own tiny background service rather than folded into SignalEngineService/SignalGuardService
    /// - it has nothing to do with either's own responsibility (signal correlation/execution, real-money
    /// circuit breaking), and a stuck bug in one must never be able to stop this cleanup from running.
    /// </summary>
    public class SignalApprovalTimeoutService : IBackgroundService
    {
        private readonly ILogger<SignalApprovalTimeoutService> _logger;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly TimeSpan _interval;

        public SignalApprovalTimeoutService(
            ILogger<SignalApprovalTimeoutService> logger,
            IConfiguration configuration,
            IDbContextFactory<TrackerContext> dbContextFactory,
            IServiceScopeFactory scopeFactory)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;
            _scopeFactory = scopeFactory;
            _interval = TimeSpan.FromSeconds(configuration.GetValue<int?>("SignalTrading:ApprovalTimeoutCheckIntervalSeconds") ?? 60);
        }

        public async Task ExecuteAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await SweepAllAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SignalApprovalTimeoutService sweep failed");
                }

                try
                {
                    await SweepAllCorrelationApprovalsAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SignalApprovalTimeoutService correlation-approval sweep failed");
                }

                try
                {
                    await Task.Delay(_interval, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        public async Task SweepAllAsync(CancellationToken ct)
        {
            using var db = _dbContextFactory.CreateDbContext();
            var now = DateTime.UtcNow;
            var expired = await db.SignalPendingApprovals
                .Include(x => x.SignalTrade).ThenInclude(x => x.SignalLink).ThenInclude(x => x.SignalGroup)
                .Where(x => x.Answer == SignalPendingApprovalAnswer.Pending && x.ExpiresAt < now)
                .ToListAsync(ct);

            if (expired.Count == 0)
                return;

            // ISignalJournal is Scoped, resolved fresh here rather than constructor-injected into this
            // singleton background service - same pattern SignalEngineService.LogGroupJournalAsync/
            // SignalGuardService.LogJournalAsync already use.
            using var scope = _scopeFactory.CreateScope();
            var journal = scope.ServiceProvider.GetRequiredService<ISignalJournal>();

            foreach (var pending in expired)
            {
                var trade = pending.SignalTrade;
                var group = trade.SignalLink.SignalGroup;

                pending.Answer = SignalPendingApprovalAnswer.Expired;
                pending.AnsweredAt = now;
                trade.Status = SignalTradeStatus.Rejected;
                trade.RejectReasonCode = SignalRejectReasonCode.ApprovalExpired.ToString();

                await journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Warning, SignalJournalEventType.ApprovalExpired,
                    before: null, after: new { PendingApprovalId = pending.Id, trade.RejectReasonCode }, ct, signalTradeId: trade.Id);

                _logger.LogInformation("SignalApprovalTimeoutService: expired pending approval {PendingApprovalId} for trade {TradeId}", pending.Id, trade.Id);
            }

            await db.SaveChangesAsync(ct);
        }

        /// <summary>TG-4 analogue of SweepAllAsync, same tick - expires an ambiguous-correlation approval
        /// still Pending past its ExpiresAt. Never executes anything (the candidate SignalPositions all stay
        /// open) - same "nothing happens" outcome an unanswered Ambiguous correlation without approval mode
        /// already has today.</summary>
        public async Task SweepAllCorrelationApprovalsAsync(CancellationToken ct)
        {
            using var db = _dbContextFactory.CreateDbContext();
            var now = DateTime.UtcNow;
            var expired = await db.SignalCorrelationPendingApprovals
                .Include(x => x.SignalGroup)
                .Where(x => x.Answer == SignalCorrelationPendingApprovalAnswer.Pending && x.ExpiresAt < now)
                .ToListAsync(ct);

            if (expired.Count == 0)
                return;

            using var scope = _scopeFactory.CreateScope();
            var journal = scope.ServiceProvider.GetRequiredService<ISignalJournal>();

            foreach (var pending in expired)
            {
                var group = pending.SignalGroup;
                pending.Answer = SignalCorrelationPendingApprovalAnswer.Expired;
                pending.AnsweredAt = now;

                await journal.LogAsync(group.UserId, group.SignalSourceId, group.Id, SignalJournalLevel.Warning, SignalJournalEventType.CorrelationApprovalExpired,
                    before: null, after: new { PendingApprovalId = pending.Id }, ct);

                _logger.LogInformation("SignalApprovalTimeoutService: expired correlation pending approval {PendingApprovalId} for group {GroupId}", pending.Id, group.Id);
            }

            await db.SaveChangesAsync(ct);
        }
    }
}
