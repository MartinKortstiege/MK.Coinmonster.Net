using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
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
    /// Signal-Trading's read-only safety net - the equivalent role Copytrading's
    /// PositionReconciliationService plays, but deliberately narrower in scope (ST-6/ST-7 plan's
    /// Design-Entscheidung #3): Signal-Trading has no Master side to reconcile against or bootstrap from, so
    /// this only ever compares each open SignalTrade against the Child's own live position/TP-SL
    /// (SignalReconciliationCalculator.Classify - the pure status-dot logic also used by the Positions page's
    /// live per-row dot). On divergence it ONLY sets SignalLink.RequiresManualSync - it NEVER places an order,
    /// NEVER calls SetPositionTpSlAsync/CancelPositionTpSlAsync, and never re-opens/enlarges anything. The one
    /// exception is pure DB bookkeeping: when the Child position for an open SignalTrade is confirmed gone
    /// (closed via the dashboard, manually on the exchange, or a missed Close signal), the row is marked
    /// Closed - exactly PositionReconciliationService's "both sides flat" cleanup (see that class's
    /// ReconcileGroupAsync doc comment), reduced to Signal-Trading's single-sided shape: there is no "Master"
    /// to also be flat, only "the Child position this row still claims to hold is actually gone".
    /// </summary>
    public class SignalReconciliationService : IBackgroundService
    {
        private readonly ILogger<SignalReconciliationService> _logger;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly IChildTradingClientFactory _clientFactory;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IServiceHeartbeatTracker _heartbeatTracker;
        private readonly TimeSpan _interval;

        public SignalReconciliationService(
            ILogger<SignalReconciliationService> logger,
            IConfiguration configuration,
            IDbContextFactory<TrackerContext> dbContextFactory,
            IChildTradingClientFactory clientFactory,
            IServiceScopeFactory scopeFactory,
            IServiceHeartbeatTracker heartbeatTracker)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;
            _clientFactory = clientFactory;
            _scopeFactory = scopeFactory;
            _heartbeatTracker = heartbeatTracker;
            _interval = TimeSpan.FromSeconds(configuration.GetValue<int?>("SignalTrading:ReconciliationIntervalSeconds") ?? 15);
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
                    _logger.LogError(ex, "SignalReconciliationService sweep failed");
                }

                _heartbeatTracker.RecordHeartbeat(ServiceHeartbeatNames.SignalReconciliation);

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
            List<SignalGroup> groups;
            using (var db = _dbContextFactory.CreateDbContext())
            {
                groups = await db.SignalGroups
                    .Where(x => x.Status == SignalGroupStatus.Active)
                    .Include(x => x.Links).ThenInclude(x => x.ChildApiKey)
                    .AsNoTracking()
                    .ToListAsync(ct);
            }

            foreach (var group in groups)
            {
                foreach (var link in group.Links.Where(x => x.Enabled))
                {
                    try
                    {
                        await ReconcileLinkAsync(group, link, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "SignalReconciliationService failed reconciling group {GroupId} link {LinkId}", group.Id, link.Id);
                    }
                }
            }
        }

        private async Task ReconcileLinkAsync(SignalGroup group, SignalLink link, CancellationToken ct)
        {
            using var db = _dbContextFactory.CreateDbContext();

            var openTrades = await db.SignalTrades
                .Where(x => x.SignalLinkId == link.Id && x.Status == SignalTradeStatus.Copied)
                .ToListAsync(ct);
            if (openTrades.Count == 0)
            {
                if (link.RequiresManualSync)
                    await SetRequiresManualSyncAsync(group, link, false, ct);
                return;
            }

            IReadOnlyList<SharedPosition> childPositions;
            try
            {
                var childClient = _clientFactory.Create(link.ChildApiKey, TradingMode.PerpetualLinear);
                childPositions = await childClient.GetPositionsAsync(ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SignalReconciliationService: failed to fetch Child positions for group {GroupId} link {LinkId}", group.Id, link.Id);
                return;
            }

            var linkDiverged = false;
            foreach (var trade in openTrades)
            {
                var positionSide = trade.Side == SharedOrderSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long;
                var childPosition = childPositions.FirstOrDefault(x => x.Symbol.Equals(trade.Symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide && x.PositionSize != 0);

                var status = SignalReconciliationCalculator.Classify(
                    childPositionExists: childPosition != null,
                    expectedTp: trade.TpPrice, actualTp: childPosition?.TakeProfitPrice,
                    expectedSl: trade.SlPrice, actualSl: childPosition?.StopLossPrice);

                switch (status)
                {
                    case SignalReconciliationStatus.BookkeepingClosed:
                        await BookkeepingCloseAsync(group, trade, ct);
                        break;
                    case SignalReconciliationStatus.Diverged:
                        linkDiverged = true;
                        break;
                }
            }

            if (linkDiverged != link.RequiresManualSync)
                await SetRequiresManualSyncAsync(group, link, linkDiverged, ct);
        }

        /// <summary>Pure bookkeeping - no order placed, no TP/SL touched. Deliberately does NOT zero out
        /// ChildQty/RealizedPnl, same as PositionReconciliationService's own "both sides flat" cleanup - they
        /// stay at their last known value, which is exactly what the Positions/Orderhistory pages' bookkeeping-
        /// row filter (Status == Closed &amp;&amp; ChildQty == 0 &amp;&amp; RealizedPnl == null) already expects.</summary>
        private async Task BookkeepingCloseAsync(SignalGroup group, SignalTrade trade, CancellationToken ct)
        {
            using var db = _dbContextFactory.CreateDbContext();
            var dbTrade = await db.SignalTrades.SingleAsync(x => x.Id == trade.Id, ct);
            if (dbTrade.Status != SignalTradeStatus.Copied)
                return; // already handled by a concurrent sweep or the normal Close path

            dbTrade.Status = SignalTradeStatus.Closed;
            dbTrade.ClosedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            _logger.LogInformation("SignalReconciliationService: group {GroupId} link {LinkId} trade {TradeId} symbol {Symbol} - Child position is gone, marking stale SignalTrade Closed", group.Id, trade.SignalLinkId, trade.Id, trade.Symbol);

            await LogJournalAsync(group.UserId, group.Id, group.SignalSourceId, SignalJournalLevel.Info, SignalJournalEventType.BookkeepingClosed,
                new { LinkId = trade.SignalLinkId, trade.Symbol, trade.Side }, ct, signalTradeId: trade.Id);
        }

        private async Task SetRequiresManualSyncAsync(SignalGroup group, SignalLink link, bool value, CancellationToken ct)
        {
            using (var db = _dbContextFactory.CreateDbContext())
            {
                var dbLink = await db.SignalLinks.SingleAsync(x => x.Id == link.Id, ct);
                dbLink.RequiresManualSync = value;
                await db.SaveChangesAsync(ct);
            }

            _logger.LogWarning("SignalReconciliationService: group {GroupId} link {LinkId} RequiresManualSync changed to {Value}", group.Id, link.Id, value);

            await LogJournalAsync(group.UserId, group.Id, group.SignalSourceId,
                value ? SignalJournalLevel.Warning : SignalJournalLevel.Info,
                value ? SignalJournalEventType.SignalReconciliationDiverged : SignalJournalEventType.SignalReconciliationRecovered,
                new { LinkId = link.Id }, ct);
        }

        // ISignalJournal is Scoped (backed by a scoped TrackerContext), so it can't be constructor-injected
        // directly into this singleton background service - same pattern as SignalGuardService.LogJournalAsync.
        private async Task LogJournalAsync(int userId, int signalGroupId, int? signalSourceId, SignalJournalLevel level, SignalJournalEventType eventType, object? after, CancellationToken ct, int? signalTradeId = null)
        {
            using var scope = _scopeFactory.CreateScope();
            var journal = scope.ServiceProvider.GetRequiredService<ISignalJournal>();
            await journal.LogAsync(userId, signalSourceId, signalGroupId, level, eventType, before: null, after, ct, signalTradeId);
        }
    }
}
