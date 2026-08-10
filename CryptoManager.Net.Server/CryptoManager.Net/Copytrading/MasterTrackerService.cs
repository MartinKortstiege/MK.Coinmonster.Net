using CryptoClients.Net.Models;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Tracks each active Copy-Gruppe's Master account (Spot or Futures) via CryptoExchange.Net's user-data
    /// trackers, classifies fills/TP/SL changes into MasterEvents, and publishes them to the MasterEvent
    /// channel for the future CopyEngine (US-4) to consume. A 30s (default) config-watch loop starts/stops
    /// per-group sessions as groups become active/paused/deleted.
    /// </summary>
    public class MasterTrackerService : IBackgroundService
    {
        private readonly ILogger<MasterTrackerService> _logger;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly IMasterEventSourceFactory _eventSourceFactory;
        private readonly IPublishOutput<MasterEvent> _publishOutput;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IServiceHeartbeatTracker _heartbeatTracker;
        private readonly IReconciliationTrigger? _reconciliationTrigger;
        private readonly TimeSpan _configWatchInterval;

        private readonly Dictionary<int, MasterGroupSession> _sessions = new();

        public MasterTrackerService(
            ILogger<MasterTrackerService> logger,
            IConfiguration configuration,
            IDbContextFactory<TrackerContext> dbContextFactory,
            IMasterEventSourceFactory eventSourceFactory,
            IPublishOutput<MasterEvent> publishOutput,
            IServiceScopeFactory scopeFactory,
            IServiceHeartbeatTracker heartbeatTracker,
            IReconciliationTrigger? reconciliationTrigger = null)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;
            _eventSourceFactory = eventSourceFactory;
            _publishOutput = publishOutput;
            _scopeFactory = scopeFactory;
            _heartbeatTracker = heartbeatTracker;
            _reconciliationTrigger = reconciliationTrigger;
            _configWatchInterval = TimeSpan.FromSeconds(configuration.GetValue<int?>("Copytrading:ConfigWatchIntervalSeconds") ?? 30);
        }

        public async Task ExecuteAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await ReconcileSessionsAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "MasterTrackerService config-watch loop exception");
                }

                _heartbeatTracker.RecordHeartbeat(ServiceHeartbeatNames.MasterTracker);

                try
                {
                    await Task.Delay(_configWatchInterval, ct);
                }
                catch (OperationCanceledException)
                {
                }
            }

            foreach (var session in _sessions.Values)
            {
                try
                {
                    await session.StopAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error stopping MasterTrackerService session for group {GroupId}", session.GroupId);
                }
            }
        }

        public async Task ReconcileSessionsAsync(CancellationToken ct)
        {
            using var db = _dbContextFactory.CreateDbContext();
            var activeGroups = await db.CopyGroups
                .Where(x => x.Status == CopyGroupStatus.Active)
                .Include(x => x.MasterAccount)
                .AsNoTracking()
                .ToListAsync(ct);

            var activeGroupIds = activeGroups.Select(x => x.Id).ToHashSet();

            foreach (var groupId in _sessions.Keys.Where(x => !activeGroupIds.Contains(x)).ToList())
            {
                var session = _sessions[groupId];
                _sessions.Remove(groupId);

                try
                {
                    await session.StopAsync();
                    _logger.LogInformation("Stopped master tracking session for group {GroupId}", groupId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error stopping master tracking session for group {GroupId}", groupId);
                }
            }

            foreach (var group in activeGroups.Where(x => !_sessions.ContainsKey(x.Id)))
            {
                try
                {
                    await StartSessionAsync(group, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error starting master tracking session for group {GroupId}", group.Id);
                }
            }
        }

        private async Task StartSessionAsync(CopyGroup group, CancellationToken ct)
        {
            var master = group.MasterAccount;

            // Neither the "Simulator" pseudo-exchange nor Bitunix is registered with CryptoClients.Net at all
            // (Bitunix.Net implements none of CryptoExchange.Net.SharedApis, confirmed via grep) -
            // CreateCredentialsForExchange throws ArgumentException("Unknown exchange name: ...") for both.
            // BitunixMasterEventSourceFactory (like SimulatorMasterEventSourceFactory) ignores this parameter
            // entirely and looks up the Master's real Key/Secret itself via its own DB lookup keyed off the
            // groupId embedded in userIdentifier - see its own StartAsync for why.
            var credentials = string.Equals(master.Exchange, "Simulator", StringComparison.OrdinalIgnoreCase) || string.Equals(master.Exchange, "Bitunix", StringComparison.OrdinalIgnoreCase)
                ? new ExchangeCredentials()
                : ExchangeCredentials.CreateFrom(master.Exchange, ExchangeCredentials.CreateCredentialsForExchange(master.Exchange, new DynamicCredentials(group.MasterTradingMode, master.Key, master.Secret, master.Pass)));

            var source = _eventSourceFactory.Create(master.Exchange, group.MasterTradingMode, $"copygroup-{group.Id}", credentials, master.Environment);
            var session = new MasterGroupSession(group.Id, group.MasterAccountId, group.UserId, source);

            source.SpotOrdersUpdated += orders => session.HandleSpotOrdersAsync(orders, evt => HandleEventAsync(session, evt));
            source.FuturesOrdersUpdated += orders => session.HandleFuturesOrdersAsync(orders, evt => HandleEventAsync(session, evt));
            source.PositionsUpdated += positions => session.HandlePositionsAsync(positions, evt => HandleEventAsync(session, evt));
            // A (re)connect is exactly the window in which an order/position update could have been missed
            // (dropped mid-disconnect, or raced against the disconnect detection itself) - request an
            // out-of-cycle PositionReconciliationService sweep instead of waiting for its own timer. Fires on
            // the initial connect too (harmless — same effect as that service's own startup pass) as well as
            // on every reconnect, which is the case this actually exists for.
            source.ConnectedChanged += connected => { if (connected) _reconciliationTrigger?.RequestReconciliation(); };

            var (started, error) = await source.StartAsync(ct);
            if (!started)
            {
                _logger.LogWarning("Failed to start master tracking session for group {GroupId} on {Exchange} ({TradingMode}): {Error}. Will retry on next config-watch pass", group.Id, master.Exchange, group.MasterTradingMode, error);
                await source.DisposeAsync();
                return;
            }

            _sessions[group.Id] = session;
            _logger.LogInformation("Started master tracking session for group {GroupId} ({Exchange}, {TradingMode})", group.Id, master.Exchange, group.MasterTradingMode);
        }

        private async Task HandleEventAsync(MasterGroupSession session, MasterEvent evt)
        {
            var dedupKey = MasterOrderClassifier.BuildDedupKey(evt);

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TrackerContext>();

            var alreadyProcessed = await db.ProcessedMasterEvents.AnyAsync(x => x.CopyGroupId == evt.GroupId && x.ExchangeEventId == dedupKey);
            if (alreadyProcessed)
                return;

            // Publish before committing the dedup row: if the process crashes in between, restart-catchup
            // may re-publish a duplicate (safe — the future CopyEngine absorbs duplicates via its CopyTrade
            // unique index), which is preferable to the dedup row permanently suppressing an event that was
            // never actually delivered to the channel.
            await _publishOutput.PublishAsync(new PublishItem<MasterEvent>(evt.Symbol) { Data = [evt] });

            db.ProcessedMasterEvents.Add(new ProcessedMasterEvent
            {
                CopyGroupId = evt.GroupId,
                ExchangeEventId = dedupKey,
                Timestamp = evt.Timestamp
            });

            // Same scope => same scoped TrackerContext instance backing both `db` and ICopyJournal, so
            // journal.LogAsync's own SaveChangesAsync commits the ProcessedMasterEvent added above too.
            var journal = scope.ServiceProvider.GetRequiredService<ICopyJournal>();
            await journal.LogAsync(session.UserId, evt.GroupId, null, CopyJournalLevel.Info, MapEventType(evt.Type), before: null, after: evt);
        }

        private static CopyJournalEventType MapEventType(MasterEventType type) => type switch
        {
            MasterEventType.EntryFilled => CopyJournalEventType.MasterEntryFilled,
            MasterEventType.ExitFilled => CopyJournalEventType.MasterExitFilled,
            MasterEventType.TpSet => CopyJournalEventType.MasterTpSet,
            MasterEventType.TpMoved => CopyJournalEventType.MasterTpMoved,
            MasterEventType.TpCancelled => CopyJournalEventType.MasterTpCancelled,
            MasterEventType.SlSet => CopyJournalEventType.MasterSlSet,
            MasterEventType.SlMoved => CopyJournalEventType.MasterSlMoved,
            MasterEventType.SlCancelled => CopyJournalEventType.MasterSlCancelled,
            MasterEventType.EntryOrderPlaced => CopyJournalEventType.MasterEntryOrderPlaced,
            MasterEventType.EntryOrderMoved => CopyJournalEventType.MasterEntryOrderMoved,
            MasterEventType.EntryOrderCancelled => CopyJournalEventType.MasterEntryOrderCancelled,
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
    }
}
