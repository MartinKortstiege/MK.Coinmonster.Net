using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Consumes MasterEvents from ChannelRegistrations.MasterEventChannel (SingleReader = true — this
    /// service's ExecuteAsync loop must be the only caller of IProcessInput&lt;MasterEvent&gt;.ReadAsync) and
    /// fans out per active CopyLink. Per-group event ordering is achieved by an internal fan-out into one
    /// unbounded Channel&lt;MasterEvent&gt; + one consumer Task per GroupId, lazily created on first event and
    /// never torn down while the service runs (a paused/deleted group simply stops receiving events, since
    /// its MasterTrackerService session already stopped publishing).
    /// </summary>
    public class CopyEngineService : IBackgroundService
    {
        private readonly ILogger<CopyEngineService> _logger;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly IProcessInput<MasterEvent> _input;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IServiceHeartbeatTracker _heartbeatTracker;
        private readonly TimeSpan _aggregationWindow;
        private readonly TimeSpan _eventProcessingTimeout;
        private readonly TimeSpan _readHeartbeatTimeout;

        // Touched only from ExecuteAsync's single loop - no locking needed (mirrors MasterTrackerService._sessions).
        private readonly Dictionary<int, Channel<MasterEvent>> _groupChannels = new();
        private readonly Dictionary<int, Task> _groupWorkers = new();

        // Cosmetic aggregation-window bookkeeping only (see MasterOrderClassifier's documented full-fill-only
        // gap) - touched concurrently by multiple group-worker Tasks, needs to be thread-safe.
        private readonly ConcurrentDictionary<(int GroupId, string Symbol), DateTime> _lastEntryFilledAt = new();

        public CopyEngineService(
            ILogger<CopyEngineService> logger,
            IConfiguration configuration,
            IDbContextFactory<TrackerContext> dbContextFactory,
            IProcessInput<MasterEvent> input,
            IServiceScopeFactory scopeFactory,
            IServiceHeartbeatTracker heartbeatTracker)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;
            _input = input;
            _scopeFactory = scopeFactory;
            _heartbeatTracker = heartbeatTracker;
            _aggregationWindow = TimeSpan.FromSeconds(configuration.GetValue<int?>("Copytrading:AggregationWindowSeconds") ?? 5);
            _eventProcessingTimeout = TimeSpan.FromSeconds(configuration.GetValue<int?>("Copytrading:EventProcessingTimeoutSeconds") ?? 60);
            _readHeartbeatTimeout = TimeSpan.FromSeconds(configuration.GetValue<int?>("Copytrading:ReadHeartbeatTimeoutSeconds") ?? 30);
        }

        public async Task ExecuteAsync(CancellationToken ct)
        {
            // This method is launched via BackgroundServiceManager as a fire-and-forget Task that is only
            // ever awaited at final app shutdown - any exception escaping this method silently kills ALL
            // copytrading processing for every group with zero log trace, so nothing below may throw out.
            try
            {
                _logger.LogInformation("CopyEngineService started");

                // Diagnostic only (2026-08-07 incident, see doc/Feature Reliability Monitoring/IMPROVEMENTS.md):
                // completely independent of _input/the channel/the read loop below, on purpose - the read-loop
                // heartbeat added earlier did NOT fire even after a confirmed fresh redeploy+restart, while
                // PositionReconciliationService kept running normally in the same process the whole time. This
                // tests the remaining, more fundamental question: is THIS Task (CopyEngineService.ExecuteAsync
                // itself) still actually being scheduled/making progress at all, independent of anything to do
                // with _input.ReadAsync specifically? If this ALSO stops logging, the problem is with this
                // method's own async continuation, not the channel/read path. Fire-and-forget is safe here -
                // failure to log a heartbeat is diagnostic-only, never something to act on/retry.
                _ = Task.Run(async () =>
                {
                    while (!ct.IsCancellationRequested)
                    {
                        _logger.LogInformation("CopyEngineService: independent heartbeat - ExecuteAsync's Task is still alive and scheduled");
                        _heartbeatTracker.RecordHeartbeat(ServiceHeartbeatNames.CopyEngine);
                        try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                        catch (OperationCanceledException) { break; }
                    }
                }, CancellationToken.None);

                var shuttingDown = false;
                while (!shuttingDown)
                {
                    // Confirmed live (2026-08-07, LaptopMK real-money accounts): a plain `await _input.ReadAsync(ct)`
                    // stopped returning at all for 90+ minutes - not an exception, not a null, just never
                    // completing - while PositionReconciliationService kept successfully publishing into the
                    // same channel the whole time. Leading theory: a lost/starved continuation wake-up (see
                    // Program.cs's ThreadPool.SetMinThreads change and doc/Feature Reliability Monitoring/
                    // IMPROVEMENTS.md), not yet proven. Bounding every read with its own short timeout - and
                    // simply retrying, sequentially, never concurrently, so ChannelReader's SingleReader
                    // contract is never violated - turns an indefinite silent stall into, at worst, a series
                    // of logged heartbeat retries, and self-heals if a single read attempt was the one that
                    // got stuck rather than the channel/reader itself being permanently wedged.
                    PublishItem<MasterEvent>? item = null;
                    while (item == null)
                    {
                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        readCts.CancelAfter(_readHeartbeatTimeout);
                        item = await _input.ReadAsync(readCts.Token);

                        if (item == null)
                        {
                            if (ct.IsCancellationRequested)
                            {
                                _logger.LogInformation("CopyEngineService: main loop cancelled - normal shutdown");
                                shuttingDown = true;
                                break;
                            }

                            _logger.LogWarning("CopyEngineService: no new Master event within {Timeout} - retrying read (heartbeat, reader loop still alive)", _readHeartbeatTimeout);
                        }
                    }

                    if (shuttingDown)
                        break;

                    foreach (var evt in item!.Data)
                    {
                        _logger.LogInformation("CopyEngineService: dispatching event {EventType}/{OrderId} for group {GroupId} to its group channel", evt.Type, evt.ExchangeOrderId, evt.GroupId);
                        var channel = GetOrCreateGroupChannel(evt.GroupId, ct);
                        await channel.Writer.WriteAsync(evt, ct);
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
                    _logger.LogError(ex, "CopyEngineService: error awaiting group worker shutdown");
                }
            }
            catch (Exception ex)
            {
                _logger.LogCritical(ex, "CopyEngineService: main loop crashed - ALL copytrading processing is now stopped until server restart");
            }
        }

        private Channel<MasterEvent> GetOrCreateGroupChannel(int groupId, CancellationToken ct)
        {
            if (_groupChannels.TryGetValue(groupId, out var existing))
                return existing;

            _logger.LogInformation("CopyEngineService: creating group worker for group {GroupId}", groupId);
            var channel = Channel.CreateUnbounded<MasterEvent>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            _groupChannels[groupId] = channel;
            _groupWorkers[groupId] = Task.Run(() => GroupWorkerLoopAsync(groupId, channel.Reader, ct), CancellationToken.None);
            return channel;
        }

        private async Task GroupWorkerLoopAsync(int groupId, ChannelReader<MasterEvent> reader, CancellationToken ct)
        {
            _logger.LogInformation("CopyEngineService: group worker for group {GroupId} started", groupId);
            try
            {
                await foreach (var evt in reader.ReadAllAsync(ct))
                {
                    _logger.LogInformation("CopyEngineService: group worker {GroupId} picked up event {EventType}/{OrderId}", groupId, evt.Type, evt.ExchangeOrderId);
                    // A stuck REST call inside ProcessEventAsync (SDK request with no/huge timeout, network
                    // hang, ...) must never permanently wedge this group's single consumer - that would
                    // silently stop ALL future processing (entries, exits, TP/SL) for the group with no
                    // logged error. Bound every event with a hard timeout so the worker always resumes.
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(_eventProcessingTimeout);
                    try
                    {
                        await ProcessEventAsync(groupId, evt, timeoutCts.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        _logger.LogError("CopyEngine group {GroupId} event processing timed out after {Timeout} for {EventType}/{OrderId}", groupId, _eventProcessingTimeout, evt.Type, evt.ExchangeOrderId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "CopyEngine group {GroupId} event processing failed for {EventType}/{OrderId}", groupId, evt.Type, evt.ExchangeOrderId);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                // Must never be silent: this Task is stored in _groupWorkers but only awaited at final
                // shutdown, so an uncaught fault here would otherwise kill the group's consumer forever
                // with zero log trace, while the writer side (unbounded channel) keeps accepting events.
                _logger.LogCritical(ex, "CopyEngine group {GroupId} worker loop crashed - group processing is now stopped until server restart", groupId);
            }
        }

        private static readonly HashSet<MasterEventType> _tpSlEventTypes = new()
        {
            MasterEventType.TpSet, MasterEventType.TpMoved, MasterEventType.TpCancelled,
            MasterEventType.SlSet, MasterEventType.SlMoved, MasterEventType.SlCancelled
        };

        private static readonly HashSet<MasterEventType> _entryOrderEventTypes = new()
        {
            MasterEventType.EntryOrderPlaced, MasterEventType.EntryOrderMoved, MasterEventType.EntryOrderCancelled
        };

        private async Task ProcessEventAsync(int groupId, MasterEvent evt, CancellationToken ct)
        {
            _logger.LogInformation("CopyEngineService: ProcessEventAsync entered for group {GroupId} event {EventType}/{OrderId}", groupId, evt.Type, evt.ExchangeOrderId);

            // Entry/ExitFilled, the six Tp/Sl variants (Prompt 2.3 — CopyTradeExecutor.HandleTpSlEventAsync)
            // and the three entry-order-mirroring variants (Prompt 2.4 — HandleEntryOrder*Async) are executed
            // here; anything else is ignored cheaply before spending a DB round-trip.
            var isTpSlEvent = _tpSlEventTypes.Contains(evt.Type);
            var isEntryOrderEvent = _entryOrderEventTypes.Contains(evt.Type);
            if (evt.Type != MasterEventType.EntryFilled && evt.Type != MasterEventType.ExitFilled && !isTpSlEvent && !isEntryOrderEvent)
            {
                _logger.LogInformation("CopyEngineService: ProcessEventAsync ignoring event type {EventType} for group {GroupId} (not a handled type)", evt.Type, groupId);
                return;
            }

            List<int> enabledLinkIds;
            using (var db = _dbContextFactory.CreateDbContext())
            {
                var group = await db.CopyGroups.Include(x => x.Links).SingleOrDefaultAsync(x => x.Id == groupId, ct);
                if (group == null || group.Status != CopyGroupStatus.Active) // pause takes effect before any executor step
                {
                    _logger.LogWarning("CopyEngineService: ProcessEventAsync skipping group {GroupId} - group is {Reason}", groupId, group == null ? "not found" : $"not Active (Status={group.Status})");
                    return;
                }

                enabledLinkIds = group.Links.Where(x => x.Enabled).Select(x => x.Id).ToList();
                _logger.LogInformation("CopyEngineService: ProcessEventAsync group {GroupId} has {LinkCount} enabled link(s)", groupId, enabledLinkIds.Count);

                // Group-level (not per-link) Master trade bookkeeping for the performance dashboard - reuses
                // this same context/group fetch, runs regardless of link count (unlike the fan-out below),
                // and is why EntryFilled/ExitFilled are handled here rather than only inside
                // CopyTradeExecutor, which never runs at all when enabledLinkIds is empty.
                if (evt.Type == MasterEventType.EntryFilled || evt.Type == MasterEventType.ExitFilled)
                {
                    var masterTradeTracker = new MasterTradeTracker(db);
                    if (evt.Type == MasterEventType.EntryFilled)
                        await masterTradeTracker.HandleEntryFilledAsync(group, evt, ct);
                    else
                        await masterTradeTracker.HandleExitFilledAsync(group, evt, ct);
                }
            }

            var isFollowupBuildout = false;
            if (evt.Type == MasterEventType.EntryFilled)
            {
                var key = (groupId, evt.Symbol);
                var now = DateTime.UtcNow;
                if (_lastEntryFilledAt.TryGetValue(key, out var last) && now - last <= _aggregationWindow)
                    isFollowupBuildout = true;
                _lastEntryFilledAt[key] = now;
            }

            // Sequential fan-out (not Task.WhenAll) - simpler/deterministic for v1; each link gets its own
            // fresh scope, so one link's failure never corrupts state used by the others.
            foreach (var linkId in enabledLinkIds)
            {
                using var scope = _scopeFactory.CreateScope();
                var executor = scope.ServiceProvider.GetRequiredService<CopyTradeExecutor>();
                try
                {
                    if (evt.Type == MasterEventType.EntryFilled)
                        await executor.HandleEntryFilledAsync(groupId, linkId, evt, isFollowupBuildout, ct);
                    else if (evt.Type == MasterEventType.ExitFilled)
                        await executor.HandleExitFilledAsync(groupId, linkId, evt, ct);
                    else if (isTpSlEvent)
                        await executor.HandleTpSlEventAsync(groupId, linkId, evt, ct);
                    else if (evt.Type == MasterEventType.EntryOrderPlaced)
                        await executor.HandleEntryOrderPlacedAsync(groupId, linkId, evt, ct);
                    else if (evt.Type == MasterEventType.EntryOrderMoved)
                        await executor.HandleEntryOrderMovedAsync(groupId, linkId, evt, ct);
                    else
                        await executor.HandleEntryOrderCancelledAsync(groupId, linkId, evt, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "CopyEngine link {LinkId} failed processing event {EventType}/{OrderId}", linkId, evt.Type, evt.ExchangeOrderId);
                }
            }
        }
    }
}
