using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Threading.Channels;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Reconciliation-first safety net for Futures copy groups.
    ///
    /// Today, MasterTrackerService/CopyEngineService close a Child position only when a matching ExitFilled
    /// event is classified from the Master's Futures order-update stream (see
    /// MasterOrderClassifier.ClassifyFuturesOrder — reduce-only fill). There is no path from the
    /// position-update stream: ClassifyPositionDiff only diffs TakeProfitPrice/StopLossPrice, never
    /// PositionSize. If that one order-update is ever missed — a websocket frame silently dropped without the
    /// connection being detected as lost, a race between an exchange's TP/SL trigger and its order push, a
    /// liquidation/ADL that may not surface as a normal order fill at all — the Child position stays open
    /// forever under the event-only design, with nothing to notice or correct it.
    ///
    /// This service is that fallback. It periodically compares each active Futures group's real Master
    /// position snapshot (REST, exchange-agnostic via CryptoExchange.Net.SharedApis — no Bybit-specific types
    /// anywhere here) against the CopyTrade rows the engine still believes are open, and for any symbol where
    /// the Master is flat but a Child copy is still marked Copied, publishes a synthetic ExitFilled
    /// MasterEvent onto the same channel CopyEngineService already consumes. That event is handled by the
    /// existing CopyEngineService/CopyTradeExecutor pipeline exactly like a real one: no order-placement
    /// logic is duplicated here, and — critically — per-group ordering against any real event still in
    /// flight for the same group is inherited for free from CopyEngineService's existing single-worker-per-
    /// group serialization (see CopyEngineService.GetOrCreateGroupChannel), rather than needing a second,
    /// separately-locked code path. CopyTradeExecutor.HandleExitFilledAsync itself is already a no-op once a
    /// trade's Status has moved off Copied, so re-publishing the same synthetic close on every sweep until
    /// the divergence is gone is safe by construction, not just by convention.
    ///
    /// Runs once immediately on start (covers a Child position left open across a server restart, since
    /// CopyEngineService itself does nothing until an event arrives — there's no ordering hazard to race),
    /// then on a timer, and on demand via IReconciliationTrigger (wired to Master session (re)connects in
    /// MasterTrackerService.StartSessionAsync — the exact window a websocket update could go missing in).
    ///
    /// Scoped to Futures groups only: Spot has no REST "current position" concept in this codebase
    /// (MasterTrackingState.SpotPositions is inferred purely from observed fills, not a queryable snapshot),
    /// so Spot reconciliation would need an entirely different design and is out of scope here.
    /// </summary>
    public class PositionReconciliationService : IBackgroundService, IReconciliationTrigger
    {
        private readonly ILogger<PositionReconciliationService> _logger;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly IChildTradingClientFactory _clientFactory;
        private readonly IPublishOutput<MasterEvent> _publishOutput;
        private readonly TimeSpan _interval;

        // Bounded to 1 and DropWrite: this is a "please sweep soon" doorbell, not a work queue - a burst of
        // reconnects across many groups should still only trigger one extra sweep (which covers every active
        // group anyway), not one per signal.
        private readonly Channel<bool> _triggerChannel = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

        public PositionReconciliationService(
            ILogger<PositionReconciliationService> logger,
            IConfiguration configuration,
            IDbContextFactory<TrackerContext> dbContextFactory,
            IChildTradingClientFactory clientFactory,
            IPublishOutput<MasterEvent> publishOutput)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;
            _clientFactory = clientFactory;
            _publishOutput = publishOutput;
            _interval = TimeSpan.FromSeconds(configuration.GetValue<int?>("Copytrading:ReconciliationIntervalSeconds") ?? 15);
        }

        public void RequestReconciliation() => _triggerChannel.Writer.TryWrite(true);

        public async Task ExecuteAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await ReconcileAllAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "PositionReconciliationService sweep failed");
                }

                try
                {
                    var delayTask = Task.Delay(_interval, ct);
                    var triggerTask = _triggerChannel.Reader.WaitToReadAsync(ct).AsTask();
                    await Task.WhenAny(delayTask, triggerTask);
                    // Whichever fired, collapse any signals that piled up during the sweep/wait into this
                    // single next pass instead of looping once per signal.
                    while (_triggerChannel.Reader.TryRead(out _)) { }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        public async Task ReconcileAllAsync(CancellationToken ct)
        {
            List<CopyGroup> groups;
            using (var db = _dbContextFactory.CreateDbContext())
            {
                groups = await db.CopyGroups
                    .Where(x => x.Status == CopyGroupStatus.Active && x.MasterTradingMode != TradingMode.Spot)
                    .Include(x => x.MasterAccount)
                    .Include(x => x.Links).ThenInclude(x => x.ChildAccount)
                    .AsNoTracking()
                    .ToListAsync(ct);
            }

            foreach (var group in groups)
            {
                try
                {
                    await ReconcileGroupAsync(group, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "PositionReconciliationService failed reconciling group {GroupId}", group.Id);
                }
            }
        }

        private async Task ReconcileGroupAsync(CopyGroup group, CancellationToken ct)
        {
            var enabledLinks = group.Links.Where(x => x.Enabled).ToList();
            var enabledLinkIds = enabledLinks.Select(x => x.Id).ToList();
            if (enabledLinkIds.Count == 0)
                return;

            var masterClient = _clientFactory.Create(group.MasterAccount, group.MasterTradingMode);
            var masterPositions = await masterClient.GetPositionsAsync(ct);

            // v1 copytrading only ever opens Long positions on the Child (CopyTradeExecutor.
            // HandleEntryFilledAsync hardcodes SharedOrderSide.Buy for every new CopyTrade, mirroring the
            // long-only assumption MasterOrderClassifier already documents for Spot). Matching only the
            // Master's Long side per symbol here is intentional and mirrors that existing v1 scope, not an
            // attempt to solve hedge-mode (independent Long+Short tracking per symbol) in isolation — that
            // would need CopyTrade to carry the PositionSide it was opened against, which it doesn't today.
            var openMasterSymbols = masterPositions
                .Where(x => x.PositionSide == SharedPositionSide.Long && x.PositionSize != 0)
                .Select(x => x.Symbol)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            using var db = _dbContextFactory.CreateDbContext();

            var openChildSymbols = await db.CopyTrades
                .Where(x => enabledLinkIds.Contains(x.CopyLinkId) && x.Status == CopyTradeStatus.Copied)
                .Select(x => x.Symbol)
                .Distinct()
                .ToListAsync(ct);

            foreach (var symbol in openChildSymbols)
            {
                if (openMasterSymbols.Contains(symbol))
                    continue;

                // Master is flat (or was never positioned) for a symbol the Child still believes is open —
                // synthesize the ExitFilled event the order-stream should have delivered. Routed through the
                // same MasterEvent channel CopyEngineService already consumes (see class doc) rather than
                // calling CopyTradeExecutor directly, so it inherits that service's per-group serialization
                // against any real event still in flight instead of a second, separately-locked code path.
                var sample = masterPositions.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase));
                var evt = new MasterEvent
                {
                    GroupId = group.Id,
                    MasterAccountId = group.MasterAccountId,
                    Symbol = symbol,
                    BaseAsset = sample?.SharedSymbol?.BaseAsset ?? string.Empty,
                    QuoteAsset = sample?.SharedSymbol?.QuoteAsset ?? string.Empty,
                    Type = MasterEventType.ExitFilled,
                    Qty = 0m,
                    Price = sample?.AverageOpenPrice ?? 0m,
                    ExchangeOrderId = $"RECON-{group.Id}-{symbol}-{DateTime.UtcNow.Ticks}",
                    Timestamp = DateTime.UtcNow
                };

                _logger.LogWarning("PositionReconciliationService: group {GroupId} has a Child copy open for {Symbol} the Master no longer holds - closing via synthesized ExitFilled", group.Id, symbol);
                await _publishOutput.PublishAsync(new PublishItem<MasterEvent>(symbol) { Data = [evt] });
            }

            // Master holds a Long position for a symbol with no corresponding Pending/Copied CopyTrade on any
            // enabled link - most likely a missed EntryFilled event, but could also be a position that
            // predates tracking. Log-only by design (see doc/Feature Copytrading/Recon.txt, Prompt 2.1):
            // auto-opening here would place a fresh entry at whatever price/quantity happens to be current
            // now, which can differ arbitrarily from the Master's actual entry - that needs an explicit
            // product decision, not a silent guess made inside a background sweep.
            foreach (var symbol in openMasterSymbols)
            {
                var hasAnyTrade = await db.CopyTrades.AnyAsync(x => enabledLinkIds.Contains(x.CopyLinkId) && x.Symbol == symbol
                    && (x.Status == CopyTradeStatus.Copied || x.Status == CopyTradeStatus.Pending), ct);
                if (!hasAnyTrade)
                    _logger.LogWarning("PositionReconciliationService: group {GroupId} Master holds an open position for {Symbol} with no matching CopyTrade on any enabled link - possible missed EntryFilled event", group.Id, symbol);
            }

            await ReconcileTpSlAsync(group, enabledLinks, db, ct);
            await ReconcileOpenOrdersAsync(group, masterClient, enabledLinks, db, ct);
        }

        /// <summary>
        /// Open-order safety net (Prompt 2.4): catches a Master EntryOrderMoved/Cancelled — or even
        /// EntryFilled — event that was itself missed, the same "event-only design has no fallback" gap this
        /// whole service exists to close (see class doc). For every Pending CopyTrade with a mirrored Child
        /// order (ChildEntryOrderId set), compares against the Master's own open Futures orders: still open
        /// with a different price/qty -> synthesize EntryOrderMoved; gone from the open list -> one extra
        /// GetOrderAsync call disambiguates Filled (synthesize EntryFilled - same race
        /// CopyTradeExecutor.HandleEntryFilledAsync's escalation handles when caught by the event path
        /// instead) from Cancelled (synthesize EntryOrderCancelled). Published through the same MasterEvent
        /// channel CopyEngineService already consumes — inherits that service's per-group serialization
        /// against any real event still in flight, not a second, separately-locked code path.
        /// </summary>
        private async Task ReconcileOpenOrdersAsync(CopyGroup group, IChildTradingClient masterClient, List<CopyLink> enabledLinks, TrackerContext db, CancellationToken ct)
        {
            var enabledLinkIds = enabledLinks.Select(x => x.Id).ToList();
            var pendingTrades = await db.CopyTrades
                .Where(x => enabledLinkIds.Contains(x.CopyLinkId) && x.Status == CopyTradeStatus.Pending && x.ChildEntryOrderId != null)
                .ToListAsync(ct);
            if (pendingTrades.Count == 0)
                return;

            IReadOnlyList<ChildOrderSnapshot> masterOpenOrders;
            try
            {
                masterOpenOrders = await masterClient.GetAllOpenOrdersAsync(ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "PositionReconciliationService: failed to fetch Master open orders for group {GroupId}", group.Id);
                return;
            }
            var masterOpenById = masterOpenOrders.ToDictionary(x => x.OrderId);

            foreach (var trade in pendingTrades)
            {
                if (masterOpenById.TryGetValue(trade.MasterOrderId, out var masterOrder))
                {
                    // Still open on the Master - check for a missed price/qty amendment.
                    if (masterOrder.Price != trade.MasterEntryPrice || masterOrder.Quantity != trade.MasterQty)
                    {
                        _logger.LogWarning("PositionReconciliationService: group {GroupId} link {LinkId} Master entry order {OrderId} price/qty differs from the Child's mirrored order - synthesizing EntryOrderMoved", group.Id, trade.CopyLinkId, trade.MasterOrderId);
                        await PublishSyntheticEntryOrderEventAsync(group, trade, MasterEventType.EntryOrderMoved, masterOrder.Price ?? trade.MasterEntryPrice, masterOrder.Quantity);
                    }
                    continue;
                }

                // Gone from the Master's open-orders list - either filled or cancelled. One extra REST call
                // disambiguates (only reached for this rarer "missed event" case, not on every trade every sweep).
                ChildOrderSnapshot? masterOrderStatus;
                try
                {
                    masterOrderStatus = await masterClient.GetOrderAsync(trade.BaseAsset, trade.QuoteAsset, trade.MasterOrderId, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "PositionReconciliationService: failed to fetch Master order {OrderId} status for group {GroupId} link {LinkId}", trade.MasterOrderId, group.Id, trade.CopyLinkId);
                    continue;
                }

                if (masterOrderStatus?.Status == SharedOrderStatus.Filled)
                {
                    _logger.LogWarning("PositionReconciliationService: group {GroupId} link {LinkId} Master entry order {OrderId} filled but the Child's mirrored order is still open - synthesizing EntryFilled", group.Id, trade.CopyLinkId, trade.MasterOrderId);
                    await PublishSyntheticEntryOrderEventAsync(group, trade, MasterEventType.EntryFilled, masterOrderStatus.AveragePrice ?? trade.MasterEntryPrice, masterOrderStatus.QuantityFilled ?? trade.MasterQty);
                }
                else if (masterOrderStatus?.Status == SharedOrderStatus.Canceled)
                {
                    _logger.LogWarning("PositionReconciliationService: group {GroupId} link {LinkId} Master entry order {OrderId} was cancelled - synthesizing EntryOrderCancelled", group.Id, trade.CopyLinkId, trade.MasterOrderId);
                    await PublishSyntheticEntryOrderEventAsync(group, trade, MasterEventType.EntryOrderCancelled, trade.MasterEntryPrice, trade.MasterQty);
                }
            }
        }

        private async Task PublishSyntheticEntryOrderEventAsync(CopyGroup group, CopyTrade trade, MasterEventType type, decimal price, decimal qty)
        {
            var evt = new MasterEvent
            {
                GroupId = group.Id,
                MasterAccountId = group.MasterAccountId,
                Symbol = trade.Symbol,
                BaseAsset = trade.BaseAsset,
                QuoteAsset = trade.QuoteAsset,
                Type = type,
                Qty = qty,
                Price = price,
                // Unlike the exit-divergence pass's synthetic ExitFilled (which HandleExitFilledAsync looks
                // up purely by CopyLinkId+Symbol+Status, so a synthetic id there is harmless), all three
                // CopyTradeExecutor handlers for these entry-order event types look the CopyTrade row up by
                // MasterOrderId == ExchangeOrderId - it MUST be the real Master order id here, or they'd
                // create a duplicate row instead of resuming this Pending one.
                ExchangeOrderId = trade.MasterOrderId,
                Timestamp = DateTime.UtcNow
            };

            await _publishOutput.PublishAsync(new PublishItem<MasterEvent>(trade.Symbol) { Data = [evt] });
        }

        /// <summary>
        /// TP/SL safety net (Prompt 2.3): CopyTradeExecutor.HandleTpSlEventAsync persists the Child-side price
        /// that *should* currently be active as CopyTrade.TpPrice/SlPrice (Soll) whenever a Master TP/SL
        /// Set/Moved/Cancelled event is processed - this catches drift against the Child's actual, live
        /// position TP/SL (Ist), e.g. a SetPositionTpSlAsync/CancelPositionTpSlAsync call that failed
        /// silently, or a manual change made directly on the Child account. Unlike the Exit-divergence pass
        /// above, this needs each link's own Child position snapshot (Master's snapshot says nothing about
        /// what's actually set on any given Child), so it's a separate per-link REST call.
        /// </summary>
        private async Task ReconcileTpSlAsync(CopyGroup group, List<CopyLink> enabledLinks, TrackerContext db, CancellationToken ct)
        {
            foreach (var link in enabledLinks)
            {
                var openTrades = await db.CopyTrades
                    .Where(x => x.CopyLinkId == link.Id && x.Status == CopyTradeStatus.Copied)
                    .ToListAsync(ct);
                if (openTrades.Count == 0)
                    continue;

                IReadOnlyList<SharedPosition> childPositions;
                try
                {
                    var childClient = _clientFactory.Create(link.ChildAccount, group.MasterTradingMode);
                    childPositions = await childClient.GetPositionsAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "PositionReconciliationService: failed to fetch Child positions for TP/SL check, group {GroupId} link {LinkId}", group.Id, link.Id);
                    continue;
                }

                foreach (var symbolGroup in openTrades.GroupBy(x => x.Symbol))
                {
                    // Mirrors HandleTpSlEventAsync's own choice of basis when multiple aggregation-window
                    // buildout rows exist for the same (link, symbol) - see that method's doc comment.
                    var desired = symbolGroup.OrderByDescending(x => x.CreatedAt).First();
                    var childPosition = childPositions.FirstOrDefault(x => x.Symbol.Equals(symbolGroup.Key, StringComparison.OrdinalIgnoreCase) && x.PositionSide == SharedPositionSide.Long);
                    if (childPosition == null)
                        continue; // no matching open Child position at all - the Exit-divergence pass above is what handles that mismatch

                    var baseAsset = childPosition.SharedSymbol?.BaseAsset ?? string.Empty;
                    var quoteAsset = childPosition.SharedSymbol?.QuoteAsset ?? string.Empty;

                    await ReconcileOneSideAsync(group, link, symbolGroup, desired, childPosition.TakeProfitPrice, isTakeProfit: true, baseAsset, quoteAsset, db, ct);
                    await ReconcileOneSideAsync(group, link, symbolGroup, desired, childPosition.StopLossPrice, isTakeProfit: false, baseAsset, quoteAsset, db, ct);
                }
            }
        }

        private async Task ReconcileOneSideAsync(CopyGroup group, CopyLink link, IGrouping<string, CopyTrade> allTradesForSymbol, CopyTrade desired, decimal? actualPrice, bool isTakeProfit, string baseAsset, string quoteAsset, TrackerContext db, CancellationToken ct)
        {
            var desiredPrice = isTakeProfit ? desired.TpPrice : desired.SlPrice;
            if (TpSlMatches(desiredPrice, actualPrice))
                return;

            var childClient = _clientFactory.Create(link.ChildAccount, group.MasterTradingMode);
            var side = isTakeProfit ? "TP" : "SL";

            if (desiredPrice == null)
            {
                // Desired state is "no TP/SL" (Master cancelled it, CopyTrade.TpPrice/SlPrice already null -
                // that's why desiredPrice is null here) but the Child still has one live: most likely a prior
                // CancelPositionTpSlAsync call in HandleTpSlEventAsync failed and was only logged, not
                // retried, until now. No DB write needed either way - the desired-null state is already
                // persisted; only the exchange-side cancel needs retrying.
                var cancelled = await childClient.CancelPositionTpSlAsync(baseAsset, quoteAsset, isTakeProfit, ct);
                if (!cancelled)
                {
                    _logger.LogWarning("PositionReconciliationService: retry-cancel of Child {Side} failed for group {GroupId} link {LinkId} symbol {Symbol}", side, group.Id, link.Id, allTradesForSymbol.Key);
                    return;
                }

                _logger.LogWarning("PositionReconciliationService: Child {Side} for group {GroupId} link {LinkId} symbol {Symbol} was set ({ActualPrice}) but should have been cancelled - corrected", side, group.Id, link.Id, allTradesForSymbol.Key, actualPrice);
                return;
            }

            // Desired price exists but doesn't match what's live on the Child (never applied, drifted, or
            // manually changed) - (re)apply it. Covers both "missing" (actualPrice == null) and "wrong value".
            var setResult = await childClient.SetPositionTpSlAsync(baseAsset, quoteAsset, isTakeProfit, desiredPrice.Value, ct);
            if (!setResult.Success)
            {
                _logger.LogWarning("PositionReconciliationService: retry-set of Child {Side}={Price} failed for group {GroupId} link {LinkId} symbol {Symbol}: {Error}", side, desiredPrice, group.Id, link.Id, allTradesForSymbol.Key, setResult.Error?.Message);
                return;
            }

            foreach (var trade in allTradesForSymbol)
            {
                if (isTakeProfit) trade.ChildTpOrderId = setResult.Data;
                else trade.ChildSlOrderId = setResult.Data;
            }
            await db.SaveChangesAsync(ct);

            _logger.LogWarning("PositionReconciliationService: Child {Side} for group {GroupId} link {LinkId} symbol {Symbol} was {ActualPrice} but should have been {DesiredPrice} - corrected", side, group.Id, link.Id, allTradesForSymbol.Key, actualPrice, desiredPrice);
        }

        /// <summary>
        /// Some exchanges (confirmed: Bybit, same convention as MasterOrderClassifier.NormalizePrice) report
        /// a TP/SL price as 0 rather than null when none is set. A small relative tolerance absorbs the
        /// exchange rounding a submitted trigger price to its own tick size, so a successful set doesn't
        /// immediately look like drift on the very next sweep.
        /// </summary>
        private static bool TpSlMatches(decimal? desired, decimal? actual)
        {
            var normalizedActual = actual is null or <= 0m ? null : actual;
            if (desired == null && normalizedActual == null)
                return true;
            if (desired == null || normalizedActual == null)
                return false;

            return Math.Abs(normalizedActual.Value - desired.Value) / desired.Value <= 0.001m;
        }
    }
}
