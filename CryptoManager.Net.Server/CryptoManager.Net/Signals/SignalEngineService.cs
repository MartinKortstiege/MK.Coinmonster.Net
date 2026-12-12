using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Threading.Channels;

namespace CryptoManager.Net.Signals
{
    /// <summary>
    /// Consumes Signals from ChannelRegistrations.SignalChannel (SingleReader = true - this service's
    /// ExecuteAsync loop must be the only caller of IProcessInput&lt;Signal&gt;.ReadAsync) and fans out per
    /// SignalGroup, then per SignalLink within that group. Mirrors CopyEngineService's per-group
    /// Channel+worker structure 1:1 (see its own doc comment for the full incident history behind that
    /// design) - strictly sequential processing within a group, fully parallel across groups.
    ///
    /// One structural difference from CopyEngineService: a MasterEvent already carries its own GroupId (one
    /// Master session per CopyGroup), but a Signal only carries a SignalSourceId - one source can back
    /// several SignalGroups, so the group(s) a given signal targets are resolved once per signal in the main
    /// read loop (ResolveTargetGroupIdsAsync) before dispatching into each target group's own channel.
    /// </summary>
    public class SignalEngineService : IBackgroundService
    {
        private readonly ILogger<SignalEngineService> _logger;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly IProcessInput<Signal> _input;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IServiceHeartbeatTracker _heartbeatTracker;
        private readonly TimeSpan _eventProcessingTimeout;
        private readonly TimeSpan _readHeartbeatTimeout;
        private readonly int _correlationApprovalTimeoutMinutes;

        // Touched only from ExecuteAsync's single loop - no locking needed, same reasoning as
        // CopyEngineService._groupChannels/_groupWorkers.
        private readonly Dictionary<int, Channel<Signal>> _groupChannels = new();
        private readonly Dictionary<int, Task> _groupWorkers = new();

        public SignalEngineService(
            ILogger<SignalEngineService> logger,
            IConfiguration configuration,
            IDbContextFactory<TrackerContext> dbContextFactory,
            IProcessInput<Signal> input,
            IServiceScopeFactory scopeFactory,
            IServiceHeartbeatTracker heartbeatTracker)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;
            _input = input;
            _scopeFactory = scopeFactory;
            _heartbeatTracker = heartbeatTracker;
            _eventProcessingTimeout = TimeSpan.FromSeconds(configuration.GetValue<int?>("SignalTrading:EventProcessingTimeoutSeconds") ?? 60);
            _readHeartbeatTimeout = TimeSpan.FromSeconds(configuration.GetValue<int?>("SignalTrading:ReadHeartbeatTimeoutSeconds") ?? 30);
            // TG-4: same config key ST-5's Open-signal approval flow already uses (SignalTradeExecutor.
            // DeferForApprovalAsync) - no separate timeout knob for an ambiguous-correlation approval.
            _correlationApprovalTimeoutMinutes = configuration.GetValue<int?>("SignalTrading:ApprovalTimeoutMinutes") ?? 15;
        }

        public async Task ExecuteAsync(CancellationToken ct)
        {
            // Same "must never throw" contract as CopyEngineService.ExecuteAsync - this Task is launched
            // fire-and-forget by BackgroundServiceManager, so an escaping exception here would silently kill
            // ALL Signal-Trading processing with zero log trace.
            try
            {
                _logger.LogInformation("SignalEngineService started");

                _ = Task.Run(async () =>
                {
                    while (!ct.IsCancellationRequested)
                    {
                        _heartbeatTracker.RecordHeartbeat(ServiceHeartbeatNames.SignalEngine);
                        try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                        catch (OperationCanceledException) { break; }
                    }
                }, CancellationToken.None);

                var shuttingDown = false;
                while (!shuttingDown)
                {
                    // Same bounded-read-with-retry pattern as CopyEngineService.ExecuteAsync - see its own
                    // doc comment for the real 90-minute-stall incident this guards against.
                    PublishItem<Signal>? item = null;
                    while (item == null)
                    {
                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        readCts.CancelAfter(_readHeartbeatTimeout);
                        item = await _input.ReadAsync(readCts.Token);

                        if (item == null)
                        {
                            if (ct.IsCancellationRequested)
                            {
                                _logger.LogInformation("SignalEngineService: main loop cancelled - normal shutdown");
                                shuttingDown = true;
                                break;
                            }

                            _logger.LogWarning("SignalEngineService: no new Signal within {Timeout} - retrying read (heartbeat, reader loop still alive)", _readHeartbeatTimeout);
                        }
                    }

                    if (shuttingDown)
                        break;

                    foreach (var signal in item!.Data)
                    {
                        List<int> targetGroupIds;
                        try
                        {
                            targetGroupIds = await ResolveTargetGroupIdsAsync(signal.SignalSourceId, ct);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "SignalEngineService: failed to resolve target groups for source {SourceId} - signal {SourceRef} dropped", signal.SignalSourceId, signal.SourceRef);
                            continue;
                        }

                        foreach (var groupId in targetGroupIds)
                        {
                            _logger.LogInformation("SignalEngineService: dispatching signal {SourceRef}/{Action} for source {SourceId} to group {GroupId}", signal.SourceRef, signal.Action, signal.SignalSourceId, groupId);
                            var channel = GetOrCreateGroupChannel(groupId, ct);
                            await channel.Writer.WriteAsync(signal, ct);
                        }
                    }
                }

                foreach (var channel in _groupChannels.Values)
                    channel.Writer.TryComplete();

                try
                {
                    await Task.WhenAll(_groupWorkers.Values);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SignalEngineService: error awaiting group worker shutdown");
                }
            }
            catch (Exception ex)
            {
                _logger.LogCritical(ex, "SignalEngineService: main loop crashed - ALL Signal-Trading processing is now stopped until server restart");
            }
        }

        private async Task<List<int>> ResolveTargetGroupIdsAsync(int signalSourceId, CancellationToken ct)
        {
            using var db = _dbContextFactory.CreateDbContext();
            return await db.SignalGroups.Where(x => x.SignalSourceId == signalSourceId).Select(x => x.Id).ToListAsync(ct);
        }

        private Channel<Signal> GetOrCreateGroupChannel(int groupId, CancellationToken ct)
        {
            if (_groupChannels.TryGetValue(groupId, out var existing))
                return existing;

            _logger.LogInformation("SignalEngineService: creating group worker for group {GroupId}", groupId);
            var channel = Channel.CreateUnbounded<Signal>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            _groupChannels[groupId] = channel;
            _groupWorkers[groupId] = Task.Run(() => GroupWorkerLoopAsync(groupId, channel.Reader, ct), CancellationToken.None);
            return channel;
        }

        private async Task GroupWorkerLoopAsync(int groupId, ChannelReader<Signal> reader, CancellationToken ct)
        {
            _logger.LogInformation("SignalEngineService: group worker for group {GroupId} started", groupId);
            try
            {
                await foreach (var signal in reader.ReadAllAsync(ct))
                {
                    // Same per-event timeout guard as CopyEngineService.GroupWorkerLoopAsync - a stuck REST
                    // call must never permanently wedge this group's single consumer.
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(_eventProcessingTimeout);
                    try
                    {
                        await ProcessSignalAsync(groupId, signal, timeoutCts.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        _logger.LogError("SignalEngine group {GroupId} signal processing timed out after {Timeout} for {SourceRef}/{Action}", groupId, _eventProcessingTimeout, signal.SourceRef, signal.Action);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "SignalEngine group {GroupId} signal processing failed for {SourceRef}/{Action}", groupId, signal.SourceRef, signal.Action);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.LogCritical(ex, "SignalEngine group {GroupId} worker loop crashed - group processing is now stopped until server restart", groupId);
            }
        }

        /// <summary>Resolves the SignalPosition this signal acts on (SignalCorrelator) exactly once per
        /// signal, group-level, before any link fan-out - see the ST-4 plan's Design-Entscheidung #4. Then
        /// fans out to every enabled SignalLink in the group, each in its own scope/try-catch so one link's
        /// failure never affects the others - mirrors CopyEngineService.ProcessEventAsync's own fan-out.</summary>
        private async Task ProcessSignalAsync(int groupId, Signal signal, CancellationToken ct)
        {
            List<int> enabledLinkIds;
            List<SignalPosition> openPositions;
            SignalGroupPositionMode positionMode;
            using (var db = _dbContextFactory.CreateDbContext())
            {
                var group = await db.SignalGroups.Include(x => x.Links).SingleOrDefaultAsync(x => x.Id == groupId, ct);
                if (group == null || group.Status != SignalGroupStatus.Active)
                {
                    _logger.LogWarning("SignalEngineService: ProcessSignalAsync skipping group {GroupId} - group is {Reason}", groupId, group == null ? "not found" : $"not Active (Status={group.Status})");
                    return;
                }

                enabledLinkIds = group.Links.Where(x => x.Enabled).Select(x => x.Id).ToList();
                openPositions = await db.SignalPositions.Where(x => x.SignalGroupId == groupId && x.Status == SignalPositionStatus.Open).ToListAsync(ct);
                positionMode = group.PositionMode;
            }

            var correlation = SignalCorrelator.Correlate(signal, openPositions, positionMode);
            var effectiveSignal = correlation.EffectiveSignal;
            int signalPositionId;

            switch (correlation.Outcome)
            {
                case CorrelationOutcome.NewPosition:
                {
                    if (effectiveSignal.Symbol == null || effectiveSignal.Side == null)
                    {
                        await LogGroupJournalAsync(groupId, effectiveSignal, SignalJournalLevel.Warning, SignalJournalEventType.Rejected, new { Reason = "OpenSignalMissingSymbolOrSide" }, ct);
                        return;
                    }

                    using var db = _dbContextFactory.CreateDbContext();
                    var position = new SignalPosition
                    {
                        SignalGroupId = groupId,
                        OpenSourceRef = effectiveSignal.SourceRef,
                        Symbol = effectiveSignal.Symbol,
                        Side = effectiveSignal.Side.Value,
                        Status = SignalPositionStatus.Open,
                        OpenedAt = DateTime.UtcNow
                    };
                    db.SignalPositions.Add(position);
                    await db.SaveChangesAsync(ct);
                    signalPositionId = position.Id;

                    await LogGroupJournalAsync(groupId, effectiveSignal, SignalJournalLevel.Info, SignalJournalEventType.PositionOpened, new { position.Symbol, position.Side, position.OpenSourceRef }, ct);
                    break;
                }

                case CorrelationOutcome.MatchedPosition:
                {
                    signalPositionId = correlation.Position!.Id;
                    await LogGroupJournalAsync(groupId, effectiveSignal, SignalJournalLevel.Info, SignalJournalEventType.PositionMatched, new { correlation.Position.Symbol, correlation.Position.Side, correlation.Position.OpenSourceRef }, ct);

                    // A Close signal closes the SignalPosition regardless of individual link outcomes below -
                    // each link still independently attempts to close its own SignalTrade (see ST-4 plan's
                    // Design-Entscheidung #4). PartialClose/ModifyTpSl never change the position's own status.
                    if (effectiveSignal.Action == SignalAction.Close)
                    {
                        using var db = _dbContextFactory.CreateDbContext();
                        var position = await db.SignalPositions.SingleAsync(x => x.Id == signalPositionId, ct);
                        position.Status = SignalPositionStatus.Closed;
                        position.ClosedAt = DateTime.UtcNow;
                        await db.SaveChangesAsync(ct);
                    }
                    break;
                }

                case CorrelationOutcome.Ambiguous:
                    await HandleAmbiguousAsync(groupId, effectiveSignal, correlation.Candidates!, ct);
                    return;

                case CorrelationOutcome.NoMatch:
                default:
                    await LogGroupJournalAsync(groupId, effectiveSignal, SignalJournalLevel.Info, SignalJournalEventType.CorrelationNoMatch, new { effectiveSignal.RefSourceRef, effectiveSignal.Symbol, effectiveSignal.Side }, ct);
                    return;
            }

            await DispatchToLinksAsync(enabledLinkIds, signalPositionId, effectiveSignal, ct);
        }

        /// <summary>TG-4: an ambiguous correlation (2+ candidate SignalPositions, no RefSourceRef to
        /// disambiguate) is only ever a dead-end journal warning UNLESS the group has at least one enabled
        /// SignalLink with ApprovalRequired=true - then it's deferred as a SignalCorrelationPendingApproval
        /// instead, so a human can pick the right candidate via SignalController's correlation-approvals
        /// endpoints (resolved by SignalCorrelationApprovalService, not this service - see that class's own
        /// doc comment for why the resume-and-dispatch logic isn't shared/extracted from here).</summary>
        private async Task HandleAmbiguousAsync(int groupId, Signal signal, IReadOnlyList<SignalPosition> candidates, CancellationToken ct)
        {
            bool anyLinkRequiresApproval;
            using (var db = _dbContextFactory.CreateDbContext())
                anyLinkRequiresApproval = await db.SignalLinks.AnyAsync(x => x.SignalGroupId == groupId && x.Enabled && x.ApprovalRequired, ct);

            if (!anyLinkRequiresApproval)
            {
                await LogGroupJournalAsync(groupId, signal, SignalJournalLevel.Warning, SignalJournalEventType.CorrelationAmbiguous,
                    new { Candidates = candidates.Select(x => new { x.Id, x.Symbol, x.Side, x.OpenSourceRef }) }, ct);
                return;
            }

            using (var db = _dbContextFactory.CreateDbContext())
            {
                var pending = new SignalCorrelationPendingApproval
                {
                    SignalGroupId = groupId,
                    SignalJson = JsonSerializer.Serialize(signal),
                    CandidatePositionIdsJson = JsonSerializer.Serialize(candidates.Select(x => x.Id)),
                    Answer = SignalCorrelationPendingApprovalAnswer.Pending,
                    CreatedAt = DateTime.UtcNow,
                    ExpiresAt = DateTime.UtcNow.AddMinutes(_correlationApprovalTimeoutMinutes)
                };
                db.SignalCorrelationPendingApprovals.Add(pending);
                await db.SaveChangesAsync(ct);

                await LogGroupJournalAsync(groupId, signal, SignalJournalLevel.Warning, SignalJournalEventType.CorrelationApprovalPending,
                    new { PendingApprovalId = pending.Id, pending.ExpiresAt, Candidates = candidates.Select(x => new { x.Id, x.Symbol, x.Side, x.OpenSourceRef }) }, ct);
            }
        }

        /// <summary>Sequential fan-out (not Task.WhenAll), same as CopyEngineService.ProcessEventAsync - each
        /// link gets its own fresh scope, so one link's failure never corrupts state used by the others.
        /// Deliberately private/not reused by SignalCorrelationApprovalService's own candidate-resolution
        /// dispatch (see that class's own doc comment) - same "duplicate rather than couple the hot path"
        /// reasoning SignalTradeExecutor already applies to its three CopyTradeExecutor-derived helpers.</summary>
        private async Task DispatchToLinksAsync(List<int> enabledLinkIds, int signalPositionId, Signal signal, CancellationToken ct)
        {
            foreach (var linkId in enabledLinkIds)
            {
                using var scope = _scopeFactory.CreateScope();
                var executor = scope.ServiceProvider.GetRequiredService<SignalTradeExecutor>();
                try
                {
                    switch (signal.Action)
                    {
                        case SignalAction.Open:
                            await executor.HandleOpenAsync(linkId, signalPositionId, signal, ct);
                            break;
                        case SignalAction.Close:
                            await executor.HandleCloseAsync(linkId, signalPositionId, signal, ct);
                            break;
                        case SignalAction.PartialClose:
                            await executor.HandlePartialCloseAsync(linkId, signalPositionId, signal, ct);
                            break;
                        case SignalAction.ModifyTpSl:
                            await executor.HandleModifyTpSlAsync(linkId, signalPositionId, signal, ct);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SignalEngine link {LinkId} failed processing signal {SourceRef}/{Action}", linkId, signal.SourceRef, signal.Action);
                }
            }
        }

        private async Task LogGroupJournalAsync(int groupId, Signal signal, SignalJournalLevel level, SignalJournalEventType eventType, object after, CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TrackerContext>();
            var group = await db.SignalGroups.AsNoTracking().SingleOrDefaultAsync(x => x.Id == groupId, ct);
            if (group == null)
                return;

            var journal = scope.ServiceProvider.GetRequiredService<ISignalJournal>();
            await journal.LogAsync(group.UserId, signal.SignalSourceId, groupId, level, eventType, before: null, after, ct);
        }
    }
}
