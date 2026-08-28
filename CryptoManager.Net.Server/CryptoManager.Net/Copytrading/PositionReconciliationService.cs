using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Publish;
using CryptoManager.Net.Services;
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
        private readonly ITelegramNotifier _telegramNotifier;
        private readonly IServiceHeartbeatTracker _heartbeatTracker;
        private readonly VolumeCalculator _volumeCalculator;
        private readonly TimeSpan _interval;

        // Bounded to 1 and DropWrite: this is a "please sweep soon" doorbell, not a work queue - a burst of
        // reconnects across many groups should still only trigger one extra sweep (which covers every active
        // group anyway), not one per signal.
        private readonly Channel<bool> _triggerChannel = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

        // Untracked-position bootstrap candidates seen on a prior sweep but not yet acted on - keyed
        // "{groupId}|{linkId}|{symbol}". See the bootstrap loop's doc comment (ReconcileGroupAsync) for why
        // bootstrapping is deliberately deferred to the sweep *after* a symbol is first observed untracked,
        // rather than acting on the very first sight of it.
        private readonly HashSet<string> _pendingBootstrapCandidates = new();

        // Consecutive-sweep confirmation counter for the orphaned-position safety net (Master flat, Child
        // still genuinely open) - keyed "{groupId}|{linkId}|{symbol}|{positionSide}", same convention as
        // _pendingBootstrapCandidates above. In-memory only, resets to empty on a restart - same accepted
        // tradeoff as the bootstrap debounce (losing at most a few sweeps' worth of confirmation progress is
        // harmless, it just restarts the count). See the orphan-detection loop in ReconcileGroupAsync.
        private readonly Dictionary<string, int> _orphanConfirmCounts = new();

        private const int OrphanConfirmSweepsRequired = 3;

        // CopySyncCalculator.ComputeAutoRecoveryTolerancePct's inputs - read once at startup like _interval
        // above, same convention as every other Copytrading:* config value in this class.
        private readonly decimal _autoRecoveryMaxTolerancePct;
        private readonly TimeSpan _autoRecoveryToleranceRamp;

        public PositionReconciliationService(
            ILogger<PositionReconciliationService> logger,
            IConfiguration configuration,
            IDbContextFactory<TrackerContext> dbContextFactory,
            IChildTradingClientFactory clientFactory,
            IPublishOutput<MasterEvent> publishOutput,
            ITelegramNotifier telegramNotifier,
            IServiceHeartbeatTracker heartbeatTracker,
            VolumeCalculator volumeCalculator)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;
            _clientFactory = clientFactory;
            _publishOutput = publishOutput;
            _telegramNotifier = telegramNotifier;
            _heartbeatTracker = heartbeatTracker;
            _volumeCalculator = volumeCalculator;
            _interval = TimeSpan.FromSeconds(configuration.GetValue<int?>("Copytrading:ReconciliationIntervalSeconds") ?? 15);
            _autoRecoveryMaxTolerancePct = configuration.GetValue<decimal?>("Copytrading:AutoRecoveryMaxTolerancePct") ?? 2.0m;
            _autoRecoveryToleranceRamp = TimeSpan.FromHours(configuration.GetValue<double?>("Copytrading:AutoRecoveryToleranceRampHours") ?? 24.0);
        }

        /// <summary>Thin wrapper around CopySyncCalculator.ComputeAutoRecoveryTolerancePct binding this
        /// service's own configured max/ramp - see that method's doc comment for the actual ramp shape.</summary>
        private decimal ComputeConfiguredAutoRecoveryTolerancePct(DateTime? requiresManualSyncSince)
            => CopySyncCalculator.ComputeAutoRecoveryTolerancePct(requiresManualSyncSince, DateTime.UtcNow, _autoRecoveryMaxTolerancePct, _autoRecoveryToleranceRamp);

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

                _heartbeatTracker.RecordHeartbeat(ServiceHeartbeatNames.PositionReconciliation);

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
                    .Include(x => x.User)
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
            // This whole service exists to catch a REAL Master's position drifting out from under the
            // event-driven pipeline (a missed websocket frame, a restart, a liquidation) by comparing REST
            // snapshots that are assumed to change slowly relative to this service's own poll/trigger latency.
            // A Simulator-Master replay violates that assumption by design - in fast mode every entry in an
            // Ablaufplan fires back-to-back with no delay, and MasterTrackerService.StartSessionAsync already
            // calls RequestReconciliation() on every session (re)start, so a sweep can - and, confirmed live,
            // reliably does - land mid-replay, see the Master already holding a position the event-driven
            // Child copy hasn't caught up to yet, and permanently flag RequiresManualSync=true before the
            // replay is even a few entries in. Since a Simulator-Master group can never hold a position that
            // "predates tracking" or gets missed by a dropped websocket frame (SimulatorMasterEventSource IS
            // the only source of truth for it), none of this service's passes are meaningful here - matches
            // CheckAndApplyDailyLimitBrakeAsync's identical Simulator-Master exemption and its reasoning.
            if (string.Equals(group.MasterAccount.Exchange, "Simulator", StringComparison.OrdinalIgnoreCase))
                return;

            var enabledLinks = group.Links.Where(x => x.Enabled).ToList();
            var enabledLinkIds = enabledLinks.Select(x => x.Id).ToList();
            if (enabledLinkIds.Count == 0)
                return;

            var masterClient = _clientFactory.Create(group.MasterAccount, group.MasterTradingMode);
            var masterPositions = await masterClient.GetPositionsAsync(ct);

            // Every (symbol, side) pair with an open Master position - NOT just distinct symbols. Accounts
            // are confirmed to run Hedge mode on both the Master and Child side (see IMPROVEMENTS.md), where
            // a symbol can have independent, simultaneous Long AND Short positions; treating them as a single
            // per-symbol entity (the old OneWay-only assumption) silently hid whichever side wasn't examined
            // first - confirmed live: the positions dashboard only ever showed one of two simultaneously-open
            // sides for the same symbol.
            var openMasterPositions = masterPositions.Where(x => x.PositionSize != 0).ToList();

            using var db = _dbContextFactory.CreateDbContext();

            // "Child open per CopyTrade, Master doesn't hold this symbol" used to be auto-closed on first
            // sight, but that was reversed after it incorrectly auto-closed a Child position right after a
            // server restart (a real recorded incident) - "Master appears empty" turned out to be a signal
            // that was actually wrong more than once that session (the SdkChildTradingClient account-mixup
            // fix, the empty-BaseAsset fix, both above), so acting on the very first sight of it,
            // irreversibly, is exactly the wrong failure mode. The safety net re-added below is deliberately
            // more cautious than that: only after OrphanConfirmSweepsRequired CONSECUTIVE sweeps confirm the
            // same divergence (a genuine, sustained state - not a single racy read), and only when the
            // position could be closed at a profit right now (never force-realizes a loss automatically) -
            // see the `else` branch below and _orphanConfirmCounts' own doc comment.
            var openChildTradesByLink = await db.CopyTrades
                .Where(x => enabledLinkIds.Contains(x.CopyLinkId) && x.Status == CopyTradeStatus.Copied)
                .Select(x => new { x.CopyLinkId, x.Symbol, x.Side })
                .Distinct()
                .ToListAsync(ct);

            // Every orphan-confirmation key actually observed as still-divergent this sweep, across every
            // link - anything belonging to this group left in _orphanConfirmCounts afterwards but NOT in
            // here has resolved (Master reappeared, or the Child side closed) and must have its counter
            // reset, otherwise a later, genuinely NEW divergence for the same (link, symbol, side) would
            // incorrectly start counting from a stale, unrelated prior count instead of 0.
            var stillDivergentKeysThisSweep = new HashSet<string>();

            foreach (var linkGroup in openChildTradesByLink.GroupBy(x => x.CopyLinkId))
            {
                var link = enabledLinks.First(x => x.Id == linkGroup.Key);
                var toCheck = linkGroup
                    .Select(x => (x.Symbol, PositionSide: x.Side == SharedOrderSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long))
                    .Where(x => !openMasterPositions.Any(mp => mp.Symbol.Equals(x.Symbol, StringComparison.OrdinalIgnoreCase) && mp.PositionSide == x.PositionSide))
                    .ToList();
                if (toCheck.Count == 0)
                    continue;

                IReadOnlyList<SharedPosition> childPositions;
                try
                {
                    var childClient = _clientFactory.Create(link.ChildAccount, group.MasterTradingMode, applySymbolMapping: true);
                    childPositions = await childClient.GetPositionsAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "PositionReconciliationService: failed to fetch Child positions for orphan-check, group {GroupId} link {LinkId}", group.Id, link.Id);
                    continue;
                }

                foreach (var (symbol, positionSide) in toCheck)
                {
                    var tradeSide = positionSide == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;
                    var realChildPosition = childPositions.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide && x.PositionSize != 0);
                    if (realChildPosition == null)
                    {
                        // Both sides are genuinely flat now (closed via the dashboard's Close button, or
                        // independently on the exchange) - pure DB bookkeeping cleanup so the row stops
                        // showing up as "open" everywhere else (TP/SL reconciliation, daily-limit counting,
                        // ...). No order placement, no event synthesis needed - there is nothing left on
                        // either side to close.
                        var staleTrades = await db.CopyTrades
                            .Where(x => x.CopyLinkId == link.Id && x.Symbol == symbol && x.Status == CopyTradeStatus.Copied && x.Side == tradeSide)
                            .ToListAsync(ct);
                        foreach (var staleTrade in staleTrades)
                        {
                            staleTrade.Status = CopyTradeStatus.Closed;
                            staleTrade.ClosedAt = DateTime.UtcNow;
                        }
                        await db.SaveChangesAsync(ct);
                        _logger.LogInformation("PositionReconciliationService: group {GroupId} link {LinkId} symbol {Symbol} side {Side} - both Master and Child are flat, marking stale CopyTrade(s) Closed", group.Id, link.Id, symbol, positionSide);
                    }
                    else
                    {
                        var orphanKey = $"{group.Id}|{link.Id}|{symbol}|{positionSide}";
                        stillDivergentKeysThisSweep.Add(orphanKey);

                        // Hardstop (Paused) means "touch nothing for this position, not even a close" -
                        // don't count towards the confirmation threshold at all while it's set, consistent
                        // with CopyTradeExecutor.HandleExitFilledAsync's own Paused-skips-exits rule (which
                        // the synthetic ExitFilled published below would hit anyway - this just avoids
                        // counting/alerting for a case that's going to be silently skipped regardless).
                        // SoftStop does NOT skip this - SoftStop still lets a real exit through, same as a
                        // normal Master-driven close.
                        var isHardstopped = await db.CopyLinkSymbolBlocks.AnyAsync(x => x.CopyLinkId == link.Id && x.Symbol == symbol && x.PositionSide == positionSide && x.Mode == CopySymbolStopMode.Paused, ct);
                        if (isHardstopped)
                        {
                            _orphanConfirmCounts.Remove(orphanKey);
                            _logger.LogWarning("PositionReconciliationService: group {GroupId} link {LinkId} has a Child copy open for {Symbol} side {Side} the Master no longer holds, but the symbol is Hardstopped - left open, no confirmation counting or alert", group.Id, link.Id, symbol, positionSide);
                            continue;
                        }

                        var confirmCount = _orphanConfirmCounts.GetValueOrDefault(orphanKey, 0) + 1;
                        _orphanConfirmCounts[orphanKey] = confirmCount;
                        _logger.LogWarning("PositionReconciliationService: group {GroupId} link {LinkId} has a Child copy open for {Symbol} side {Side} the Master no longer holds - left open for manual review (Close button on the positions dashboard), confirm {Count}/{Required}", group.Id, link.Id, symbol, positionSide, confirmCount, OrphanConfirmSweepsRequired);

                        if (confirmCount < OrphanConfirmSweepsRequired)
                            continue;

                        var isProfitable = realChildPosition.UnrealizedPnl is > 0m;

                        // Alert exactly once, on the sweep the threshold is first reached - not on every
                        // subsequent sweep while still waiting for the loss case to turn profitable (avoids
                        // spamming an alert every ReconciliationIntervalSeconds).
                        if (confirmCount == OrphanConfirmSweepsRequired)
                        {
                            var detectionJournal = new CopyJournal(db);
                            await detectionJournal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Warning, CopyJournalEventType.OrphanedPositionDetected,
                                before: null, after: new { Symbol = symbol, PositionSide = positionSide, LinkId = link.Id, realChildPosition.UnrealizedPnl, WillAutoClose = isProfitable }, ct);

                            if (group.User.NotifyAlertTelegram && !string.IsNullOrEmpty(group.User.TelegramChatId))
                            {
                                var message = isProfitable
                                    ? $"⚠️ Orphaned position {symbol} {positionSide} (link {link.Id}): Master closed but Child is still open - currently profitable (PnL {realChildPosition.UnrealizedPnl:0.##}), auto-closing now."
                                    : $"⚠️ Orphaned position {symbol} {positionSide} (link {link.Id}): Master closed but Child is still open, currently at a loss (PnL {realChildPosition.UnrealizedPnl:0.##}) - NOT auto-closed, will close automatically once profitable. Please review.";
                                try { await _telegramNotifier.NotifyAsync(message, group.User.TelegramChatId, group.User.TelegramAlertsTopicId, ct); }
                                catch (Exception ex) { _logger.LogWarning(ex, "PositionReconciliationService: failed to send orphaned-position Telegram alert for group {GroupId} link {LinkId} symbol {Symbol}", group.Id, link.Id, symbol); }
                            }
                        }

                        if (!isProfitable)
                            continue; // stays open, re-checked fresh every sweep - closes the first sweep it turns profitable, without a repeat alert

                        var openTradesForClose = await db.CopyTrades
                            .Where(x => x.CopyLinkId == link.Id && x.Symbol == symbol && x.Status == CopyTradeStatus.Copied && x.Side == tradeSide)
                            .ToListAsync(ct);
                        var masterQtyToClose = openTradesForClose.Sum(x => x.MasterQty);
                        if (masterQtyToClose <= 0m)
                            masterQtyToClose = realChildPosition.PositionSize; // shouldn't normally happen (toCheck's own source), defensive fallback

                        var (baseAsset, quoteAsset) = CopySyncCalculator.SplitUsdtQuotedSymbol(realChildPosition);
                        decimal? referencePrice = null;
                        try
                        {
                            var childClient = _clientFactory.Create(link.ChildAccount, group.MasterTradingMode, applySymbolMapping: true);
                            referencePrice = await childClient.GetLastPriceAsync(baseAsset, quoteAsset, ct);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "PositionReconciliationService: failed to fetch a live reference price for orphan auto-close, group {GroupId} link {LinkId} symbol {Symbol} - falling back to the position's own entry price", group.Id, link.Id, symbol);
                        }

                        _logger.LogWarning("PositionReconciliationService: group {GroupId} link {LinkId} symbol {Symbol} side {Side} - auto-closing confirmed orphaned position (profitable, PnL {UnrealizedPnl}), publishing synthetic exit event", group.Id, link.Id, symbol, positionSide, realChildPosition.UnrealizedPnl);

                        var closeEvt = new MasterEvent
                        {
                            GroupId = group.Id,
                            MasterAccountId = group.MasterAccountId,
                            Symbol = symbol,
                            BaseAsset = baseAsset,
                            QuoteAsset = quoteAsset,
                            Type = MasterEventType.ExitFilled,
                            Qty = masterQtyToClose,
                            Price = referencePrice ?? realChildPosition.AverageOpenPrice ?? 0m,
                            PositionSide = positionSide,
                            ExchangeOrderId = $"reconcile-orphanclose|{symbol}|{positionSide}|{DateTime.UtcNow.Ticks}",
                            Timestamp = DateTime.UtcNow
                        };
                        await _publishOutput.PublishAsync(new PublishItem<MasterEvent>(symbol) { Data = [closeEvt] });

                        var closeJournal = new CopyJournal(db);
                        await closeJournal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Warning, CopyJournalEventType.OrphanedPositionAutoClosed,
                            before: null, after: new { Symbol = symbol, PositionSide = positionSide, LinkId = link.Id, realChildPosition.UnrealizedPnl, ClosedQty = masterQtyToClose }, ct);

                        _orphanConfirmCounts.Remove(orphanKey);
                    }
                }
            }

            // Reset the confirmation counter for anything belonging to this group that resolved since the
            // last sweep (see stillDivergentKeysThisSweep's own doc comment above).
            foreach (var staleKey in _orphanConfirmCounts.Keys.Where(k => k.StartsWith($"{group.Id}|", StringComparison.Ordinal) && !stillDivergentKeysThisSweep.Contains(k)).ToList())
                _orphanConfirmCounts.Remove(staleKey);

            // Master holds a position (Long or Short) for a symbol with no corresponding Pending/Copied
            // CopyTrade on a given enabled link - most likely a position that predates tracking (server restart while the
            // Master already held it - the exact "state after restart" gap reported live) or a missed
            // EntryFilled event. Bootstraps a CopyTrade row per affected link reflecting current reality
            // (Master's real qty/price, Child's real qty/price - whatever that actually is, even 0)
            // instead of leaving it untracked forever: without a CopyTrade row, nothing here (TP/SL
            // reconciliation, the exit-divergence pass above, HandleExitFilledAsync's own event-driven path)
            // would ever notice or correctly close/update it once the Master eventually exits, and it would
            // never show up as tracked history. Deliberately does NOT place any Child order itself -
            // ReconcileSyncStatusAsync (next) will flag the link RequiresManualSync since the bootstrapped
            // Child qty (real, likely 0 or stale) won't match Master*Factor, and the user must explicitly
            // click "Copy" on the dashboard to actually place the mirroring order - copying must never
            // itself open/enlarge a position unattended.
            foreach (var sample in openMasterPositions)
            {
                var symbol = sample.Symbol;
                var positionSide = sample.PositionSide;
                var tradeSide = positionSide == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;
                var (sampleBaseAsset, sampleQuoteAsset) = CopySyncCalculator.SplitUsdtQuotedSymbol(sample);

                foreach (var link in enabledLinks)
                {
                    var hasTrade = await db.CopyTrades.AnyAsync(x => x.CopyLinkId == link.Id && x.Symbol == symbol && x.Side == tradeSide
                        && (x.Status == CopyTradeStatus.Copied || x.Status == CopyTradeStatus.Pending), ct);
                    var candidateKey = $"{group.Id}|{link.Id}|{symbol}|{positionSide}";
                    if (hasTrade)
                    {
                        // The event-driven pipeline (HandleEntryFilledAsync) caught up on its own - nothing
                        // to bootstrap after all.
                        _pendingBootstrapCandidates.Remove(candidateKey);
                        continue;
                    }

                    // Deliberately deferred to the sweep *after* a symbol is first observed untracked, not
                    // acted on immediately: confirmed live, a Master trade that's still "in flight" through
                    // the event-driven pipeline (order fill classified, published, awaiting
                    // CopyEngineService/CopyTradeExecutor.HandleEntryFilledAsync) can race this bootstrap by
                    // mere seconds - a bootstrap row and the real event's own row both landed Copied for the
                    // exact same (link, symbol) within ~2s of each other, and every later reconciliation
                    // sweep for that symbol then crashed ("Sequence contains more than one element") because
                    // SyncChildToMasterAsync expects at most one Copied row per (link, symbol). Requiring the
                    // symbol to still be untracked on a second, later sweep (~15-30s later, this service's
                    // own interval) gives the real event pipeline - which normally completes within a few
                    // seconds (order placement + a short fill-confirmation poll) - time to win that race
                    // first; a position that genuinely predates tracking doesn't need to be bootstrapped
                    // instantly, only eventually.
                    if (_pendingBootstrapCandidates.Add(candidateKey))
                        continue;

                    _pendingBootstrapCandidates.Remove(candidateKey);

                    var childQty = 0m;
                    decimal? childEntryPrice = null;
                    try
                    {
                        var childClient = _clientFactory.Create(link.ChildAccount, group.MasterTradingMode, applySymbolMapping: true);
                        var childPosition = (await childClient.GetPositionsAsync(ct))
                            .FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide);
                        childQty = childPosition?.PositionSize ?? 0m;
                        childEntryPrice = childPosition?.AverageOpenPrice;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "PositionReconciliationService: failed to fetch Child position while bootstrapping untracked Master position, group {GroupId} link {LinkId} symbol {Symbol} side {Side}", group.Id, link.Id, symbol, positionSide);
                    }

                    var masterTradeId = await new MasterTradeTracker(db).FindOrCreateOpenMasterTradeIdAsync(
                        group.Id, symbol, positionSide, sampleBaseAsset, sampleQuoteAsset, sample.PositionSize, sample.AverageOpenPrice ?? 0m, ct);

                    var trade = new CopyTrade
                    {
                        CopyLinkId = link.Id,
                        // No real Master order id is known for a position that predates tracking - unique
                        // and stable enough (never reused across sweeps once this row exists, since the
                        // hasTrade check above then finds it) without colliding with any real numeric
                        // exchange order id. MasterTradeId (below) is the real link now - this string stays
                        // purely a human-readable "how did this row come to exist" marker.
                        MasterOrderId = $"BOOTSTRAP-{link.Id}-{symbol}-{positionSide}-{DateTime.UtcNow.Ticks}",
                        MasterTradeId = masterTradeId,
                        Symbol = symbol,
                        BaseAsset = sampleBaseAsset,
                        QuoteAsset = sampleQuoteAsset,
                        Side = tradeSide,
                        MasterQty = sample.PositionSize,
                        MasterEntryPrice = sample.AverageOpenPrice ?? 0m,
                        ChildQty = childQty,
                        ChildEntryPrice = childEntryPrice,
                        Status = CopyTradeStatus.Copied,
                        CreatedAt = DateTime.UtcNow
                    };
                    db.CopyTrades.Add(trade);
                    await db.SaveChangesAsync(ct);

                    _logger.LogWarning("PositionReconciliationService: group {GroupId} link {LinkId} bootstrapped untracked Master position {Symbol} side {Side} (MasterQty={MasterQty}, ChildQty={ChildQty}) - manual sync required", group.Id, link.Id, symbol, positionSide, trade.MasterQty, childQty);
                }
            }

            await ReconcileSyncStatusAsync(group, enabledLinks, masterPositions, db, ct);
            await ReconcileTpSlAsync(group, enabledLinks, masterPositions, db, ct);
            await ReconcileOpenOrdersAsync(group, masterClient, enabledLinks, db, ct);
        }

        /// <summary>
        /// Sets/clears CopyLink.RequiresManualSync per enabled link: true once the Child's live position for
        /// any symbol the Master currently holds has drifted from Master*Factor by more than
        /// SyncThresholdPct (e.g. a missed entry-enlargement event, a position orphaned by a server outage,
        /// or manual action on either account). HandleEntryFilledAsync consults this flag to block
        /// placing/enlarging a NEW Child entry while set - exits and TP/SL are never gated by it
        /// (PositionReconciliationService's other passes, and CopyTradeExecutor's exit/TP-SL handlers, all
        /// run unconditionally). Cleared automatically the next time a sweep finds every currently-held
        /// symbol back within tolerance.
        ///
        /// Deliberately flag-only, never auto-corrects by placing an order (see IMPROVEMENTS.md - a prior
        /// version of this method auto-corrected via CopyTradeExecutor.SyncChildToMasterAsync starting from
        /// the second sweep after startup; reported live via Trade 84 that this can re-open/enlarge a Child
        /// position at a stale, possibly very unfavorable price after a longer outage or fast market move -
        /// an orphaned position predating a restart is fundamentally different from a live divergence caused
        /// by bypassing the event pipeline, and this method can't tell the two apart from a REST snapshot
        /// alone). The dashboard now shows a red/green sync-status dot per row instead, and the human decides
        /// via the "Copy" button - see IMPROVEMENTS.md for the tracked follow-up on a smarter, bounded
        /// auto-resync (e.g. only within a price-deviation cap, or only while a minimum profit ratio is
        /// still guaranteed).
        /// </summary>
        private async Task ReconcileSyncStatusAsync(CopyGroup group, List<CopyLink> enabledLinks, IReadOnlyList<SharedPosition> masterPositions, TrackerContext db, CancellationToken ct)
        {
            // Keyed by (Symbol, PositionSide) - NOT symbol alone - since Hedge-mode accounts can hold
            // independent Long AND Short positions for the same symbol simultaneously, each needing its own
            // comparison. Keeps the actual SharedPosition (not just the signed qty) - TryOpportunisticAutomaticRecoveryAsync
            // below needs AverageOpenPrice too.
            var openMasterPositionsByKey = masterPositions
                .Where(x => x.PositionSize != 0)
                .ToDictionary(x => (x.Symbol, x.PositionSide));

            // Recovery modes of links found out-of-sync THIS sweep, tracked locally rather than re-read from
            // `enabledLinks` after the loop - enabledLinks is a detached snapshot from ReconcileAllAsync's own
            // (already-disposed) outer db context, never the same object instances SetRequiresManualSyncAsync
            // mutates below (a separate `db.CopyLinks.FindAsync` result, in THIS sweep's own db context) - so
            // its RequiresManualSync values would still reflect the state from BEFORE this sweep's updates,
            // making UpdateTelegramSyncSeverityAsync's severity computation lag one full sweep behind reality.
            var outOfSyncThisSweep = new List<CopyLinkRecoveryMode>();

            foreach (var link in enabledLinks)
            {
                bool inSync;
                IReadOnlyList<SharedPosition> childPositions = [];
                if (openMasterPositionsByKey.Count == 0)
                {
                    inSync = true; // Master flat everywhere - trivially in sync, nothing to compare.
                }
                else
                {
                    try
                    {
                        var childClient = _clientFactory.Create(link.ChildAccount, group.MasterTradingMode, applySymbolMapping: true);
                        childPositions = await childClient.GetPositionsAsync(ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "PositionReconciliationService: failed to fetch Child positions for sync-status check, group {GroupId} link {LinkId}", group.Id, link.Id);
                        if (link.RequiresManualSync) // best-effort carry-forward of the last known state
                            outOfSyncThisSweep.Add(link.OutOfSyncRecoveryMode);
                        continue;
                    }

                    inSync = true;
                    foreach (var ((symbol, side), masterPosition) in openMasterPositionsByKey)
                    {
                        var signedMasterQty = CopySyncCalculator.SignedQty(masterPosition.PositionSize, side);
                        var childPosition = childPositions.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == side && x.PositionSize != 0);
                        var signedChildQty = childPosition == null ? 0m : CopySyncCalculator.SignedQty(childPosition.PositionSize, childPosition.PositionSide);
                        if (!CopySyncCalculator.IsInSync(signedMasterQty, link.Factor, signedChildQty))
                            inSync = false;
                    }
                }

                if (inSync)
                {
                    if (link.RequiresManualSync)
                        await SetRequiresManualSyncAsync(group, link, false, db, ct);
                    continue;
                }

                outOfSyncThisSweep.Add(link.OutOfSyncRecoveryMode);

                if (!link.RequiresManualSync)
                    await SetRequiresManualSyncAsync(group, link, true, db, ct);

                if (link.OutOfSyncRecoveryMode == CopyLinkRecoveryMode.Automatic)
                    await TryOpportunisticAutomaticRecoveryAsync(group, link, openMasterPositionsByKey, childPositions, ct);
            }

            await UpdateTelegramSyncSeverityAsync(group, outOfSyncThisSweep, db, ct);
        }

        /// <summary>Group-wide "traffic light" for Telegram alerting, independent of (and in addition to)
        /// SetRequiresManualSyncAsync's own per-link RequiresManualSyncChanged journal entry, which still logs
        /// every individual link's flip for the History view but no longer forwards to Telegram itself (see
        /// its own doc comment). Recomputed fresh every sweep from outOfSyncThisSweep - the recovery modes of
        /// every link ReconcileSyncStatusAsync's own loop just found out of sync THIS sweep, tracked locally
        /// there rather than re-derived from enabledLinks (a detached snapshot that never reflects this
        /// sweep's own SetRequiresManualSyncAsync updates - see that loop's own comment) - and compared
        /// against the persisted CopyGroup.LastTelegramSyncSeverity - an alert (and the stored value) only
        /// changes when the aggregate severity actually differs from last time, so a Master that keeps trading
        /// an already-out-of-sync symbol (each attempt logging its own "Rejected" journal entry) no longer
        /// re-alerts on every single attempt - confirmed live as the actual source of the Telegram warning
        /// spam this was built to fix, not the per-link flip itself (that was already transition-gated). See
        /// CopyGroup.LastTelegramSyncSeverity's own doc comment for the exact Green/Yellow/Red definition.</summary>
        private async Task UpdateTelegramSyncSeverityAsync(CopyGroup group, List<CopyLinkRecoveryMode> outOfSyncThisSweep, TrackerContext db, CancellationToken ct)
        {
            var severity = outOfSyncThisSweep.Count == 0
                ? CopyGroupTelegramSyncSeverity.Green
                : outOfSyncThisSweep.All(x => x == CopyLinkRecoveryMode.Automatic)
                    ? CopyGroupTelegramSyncSeverity.Yellow
                    : CopyGroupTelegramSyncSeverity.Red;

            if (severity == group.LastTelegramSyncSeverity)
                return;

            var trackedGroup = await db.CopyGroups.FindAsync([group.Id], ct);
            if (trackedGroup == null)
                return;

            var previousSeverity = trackedGroup.LastTelegramSyncSeverity;
            trackedGroup.LastTelegramSyncSeverity = severity;
            await db.SaveChangesAsync(ct);
            _logger.LogWarning("PositionReconciliationService: group {GroupId} Telegram sync severity changed {Previous} -> {New}", group.Id, previousSeverity, severity);

            if (!group.User.NotifyAlertTelegram || string.IsNullOrEmpty(group.User.TelegramChatId))
                return;

            var (emoji, statusText) = severity switch
            {
                CopyGroupTelegramSyncSeverity.Green => ("\U0001F7E2", "wieder vollständig synchron"),
                CopyGroupTelegramSyncSeverity.Yellow => ("\U0001F7E1", "out of sync (wird automatisch synchronisiert, sobald der Preis günstig ist)"),
                _ => ("\U0001F534", "out of sync (mindestens ein Link benötigt manuelles Copy)")
            };
            var message = $"{emoji} Copy-Gruppe '{group.Name}': {statusText}.";
            try { await _telegramNotifier.NotifyAsync(message, group.User.TelegramChatId, group.User.TelegramAlertsTopicId, ct); }
            catch (Exception ex) { _logger.LogWarning(ex, "PositionReconciliationService: failed to send sync-severity Telegram alert for group {GroupId} ({Previous} -> {New})", group.Id, previousSeverity, severity); }
        }

        /// <summary>
        /// Automatic mode's second recovery trigger, alongside CopyTradeExecutor's live-entry-fill-event one
        /// (EvaluateAutomaticRecoveryAsync): a divergence discovered purely via position polling - e.g. a
        /// Master fill that happened entirely during a server outage - never produces a MasterEntryFilled
        /// event to react to (MasterOrderClassifier.ClassifyPositionDiff only ever synthesizes ExitFilled
        /// from a poll diff, never an entry - see its doc comment). Without this, an Automatic link could
        /// stay stuck waiting for "the next Master action" forever if the Master never trades that symbol
        /// again - confirmed live: SUSHIUSDT's Short grew during an outage, RequiresManualSync flipped true,
        /// but nothing ever re-synced it since no entry-fill event existed to react to.
        ///
        /// Only eligible when the Child needs to GROW (same direction as Master, undersized or flat) - an
        /// oversized or wrong-side Child is left for the exit-divergence pass/manual review, unchanged.
        ///
        /// Deliberately pre-checks favorability here (using a live ticker price - there's no fill price to
        /// react to) and only publishes a synthetic MasterEntryFilled event once it's already favorable. If
        /// not favorable, nothing is published/recorded at all, so every sweep gets a free re-check without
        /// ever spamming a Rejected CopyTrade row - HandleEntryFilledAsync's event-driven path would
        /// otherwise create one per attempt, risking tripping CheckAndApplyDailyLimitBrakeAsync's 24h
        /// counter on a slow-moving market. The synthetic event's ExchangeOrderId is stable per distinct
        /// Master position size (not time-varying): HandleEntryFilledAsync's own "already-finished trade for
        /// this MasterOrderId" duplicate check makes a repeat publish for the same size a safe no-op once
        /// the first attempt has been processed either way - it only becomes eligible to fire again once the
        /// Master's position size itself changes. CopyTradeExecutor.EvaluateAutomaticRecoveryAsync
        /// independently re-confirms favorability once the event actually arrives - this is only a gate on
        /// whether to bother publishing at all, not a replacement for that check.
        /// </summary>
        private async Task TryOpportunisticAutomaticRecoveryAsync(CopyGroup group, CopyLink link, Dictionary<(string Symbol, SharedPositionSide Side), SharedPosition> openMasterPositionsByKey, IReadOnlyList<SharedPosition> childPositions, CancellationToken ct)
        {
            foreach (var ((symbol, side), masterPosition) in openMasterPositionsByKey)
            {
                var childPosition = childPositions.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == side && x.PositionSize != 0);
                var signedMasterQty = CopySyncCalculator.SignedQty(masterPosition.PositionSize, side);
                var signedChildQty = childPosition == null ? 0m : CopySyncCalculator.SignedQty(childPosition.PositionSize, childPosition.PositionSide);
                if (CopySyncCalculator.IsInSync(signedMasterQty, link.Factor, signedChildQty))
                    continue;

                var desiredSignedChildQty = signedMasterQty * link.Factor;
                if (signedChildQty != 0m && Math.Sign(desiredSignedChildQty) != Math.Sign(signedChildQty))
                    continue; // Child sitting on the wrong side entirely - manual review, not this path
                if (Math.Abs(signedChildQty) >= Math.Abs(desiredSignedChildQty))
                    continue; // Child is oversized, not undersized - a reduction, not this path's concern

                var (baseAsset, quoteAsset) = CopySyncCalculator.SplitUsdtQuotedSymbol(masterPosition);
                decimal? livePrice;
                try
                {
                    var childClient = _clientFactory.Create(link.ChildAccount, group.MasterTradingMode, applySymbolMapping: true);
                    livePrice = await childClient.GetLastPriceAsync(baseAsset, quoteAsset, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "PositionReconciliationService: failed to fetch a live price for opportunistic automatic recovery, group {GroupId} link {LinkId} symbol {Symbol}", group.Id, link.Id, symbol);
                    continue;
                }
                if (livePrice is not > 0)
                    continue;

                var tolerancePct = ComputeConfiguredAutoRecoveryTolerancePct(link.RequiresManualSyncSince);
                if (!CopySyncCalculator.IsAutomaticRecoveryFavorable(livePrice.Value, masterPosition.PositionSize, link.Factor, masterPosition.AverageOpenPrice, childPosition, side, tolerancePct))
                    continue;

                _logger.LogInformation("PositionReconciliationService: group {GroupId} link {LinkId} symbol {Symbol} side {Side} - opportunistic automatic recovery favorable at live price {Price} (tolerance {TolerancePct}%), publishing synthetic entry event", group.Id, link.Id, symbol, side, livePrice.Value, tolerancePct);

                var evt = new MasterEvent
                {
                    GroupId = group.Id,
                    MasterAccountId = group.MasterAccountId,
                    Symbol = symbol,
                    BaseAsset = baseAsset,
                    QuoteAsset = quoteAsset,
                    Type = MasterEventType.EntryFilled,
                    Qty = masterPosition.PositionSize,
                    Price = livePrice.Value,
                    PositionSide = side,
                    ExchangeOrderId = $"reconcile-autorecovery|{symbol}|{side}|{masterPosition.PositionSize:0.########}",
                    Timestamp = DateTime.UtcNow
                };

                await _publishOutput.PublishAsync(new PublishItem<MasterEvent>(symbol) { Data = [evt] });
            }
        }

        private async Task SetRequiresManualSyncAsync(CopyGroup group, CopyLink link, bool value, TrackerContext db, CancellationToken ct)
        {
            var trackedLink = await db.CopyLinks.FindAsync([link.Id], ct);
            if (trackedLink == null)
                return;

            trackedLink.RequiresManualSync = value;
            trackedLink.RequiresManualSyncSince = value ? DateTime.UtcNow : null;
            await db.SaveChangesAsync(ct);
            _logger.LogWarning("PositionReconciliationService: group {GroupId} link {LinkId} RequiresManualSync changed to {Value}", group.Id, link.Id, value);

            // Plain CopyJournal, NOT wrapped in CopyJournalTelegramDecorator - this per-LINK flip still gets
            // logged for the History view, but no longer forwards to Telegram itself. Telegram alerting for
            // "out of sync" now happens exactly once per actual GROUP-level severity change, in
            // UpdateTelegramSyncSeverityAsync (called right after this method's own foreach loop finishes) -
            // forwarding here too used to double up with that, and on its own already fired again on every
            // repeated "Rejected" journal entry a Master kept generating while a link stayed out of sync
            // (confirmed live as the actual spam source, not this per-link flip, which was already correctly
            // transition-gated).
            var journal = new CopyJournal(db);
            await journal.LogAsync(group.UserId, group.Id, null,
                value ? CopyJournalLevel.Warning : CopyJournalLevel.Info,
                CopyJournalEventType.RequiresManualSyncChanged,
                before: new { RequiresManualSync = !value },
                after: new { RequiresManualSync = value, LinkId = link.Id, link.ChildAccountId },
                ct);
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
        /// TP/SL safety net (Prompt 2.3, widened after a confirmed live gap - see IMPROVEMENTS.md). The
        /// desired Child TP/SL is now derived fresh every sweep directly from the Master's own LIVE position
        /// (masterPositions, the same REST snapshot ReconcileGroupAsync already fetched) via the same
        /// entry-price-ratio translation CopyTradeExecutor.HandleTpSlEventAsync uses - NOT read from
        /// CopyTrade.TpPrice/SlPrice, which is only ever written by that same event-driven handler and can
        /// permanently miss a value: confirmed live, a Master position whose TP/SL is already set by the time
        /// the Position tracker's very first poll observes it (no prior "unset" state to diff against) fires
        /// TpSet/SlSet before HandleEntryFilledAsync has necessarily created the matching CopyTrade row yet
        /// (the Order tracker and Position tracker poll/push independently, with no ordering guarantee
        /// between them) - HandleTpSlEventAsync then finds nothing open to attach it to and silently no-ops,
        /// and since ClassifyPositionDiff only emits Set/Moved/Cancelled on an actual transition (deduped via
        /// a key with no timestamp component), that exact value is never re-emitted and was lost forever
        /// under the old "trust CopyTrade.TpPrice" design - this sweep is what now catches and repairs it,
        /// exactly like ReconcileSyncStatusAsync already does for quantity drift.
        /// </summary>
        private async Task ReconcileTpSlAsync(CopyGroup group, List<CopyLink> enabledLinks, IReadOnlyList<SharedPosition> masterPositions, TrackerContext db, CancellationToken ct)
        {
            foreach (var link in enabledLinks)
            {
                var openTrades = await db.CopyTrades
                    .Where(x => x.CopyLinkId == link.Id && x.Status == CopyTradeStatus.Copied)
                    .ToListAsync(ct);
                if (openTrades.Count == 0)
                    continue;

                var childClient = _clientFactory.Create(link.ChildAccount, group.MasterTradingMode, applySymbolMapping: true);
                IReadOnlyList<SharedPosition> childPositions;
                try
                {
                    childPositions = await childClient.GetPositionsAsync(ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "PositionReconciliationService: failed to fetch Child positions for TP/SL check, group {GroupId} link {LinkId}", group.Id, link.Id);
                    continue;
                }

                foreach (var symbolSideGroup in openTrades.GroupBy(x => (x.Symbol, Side: x.Side == SharedOrderSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long)))
                {
                    var (symbol, positionSide) = symbolSideGroup.Key;

                    // Same "skip TP/SL entirely while a CopyLinkSymbolBlock exists" rule as CopyTradeExecutor.
                    // HandleTpSlEventAsync (either SoftStop or Paused/Hardstop) - previously missing here
                    // entirely, confirmed live: a manually-set Child TP kept getting cancelled by this sweep
                    // every ~15s even with the symbol Hardstopped, because this background service never
                    // checked the block at all - only the event-driven executor path did.
                    var isBlocked = await db.CopyLinkSymbolBlocks.AnyAsync(x => x.CopyLinkId == link.Id && x.Symbol == symbol && x.PositionSide == positionSide, ct);
                    if (isBlocked)
                        continue;

                    // Mirrors HandleTpSlEventAsync's own choice of basis when multiple aggregation-window
                    // buildout rows exist for the same (link, symbol, side) - see that method's doc comment.
                    var desired = symbolSideGroup.OrderByDescending(x => x.CreatedAt).First();
                    var masterPosition = masterPositions.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide && x.PositionSize != 0);
                    var childPosition = childPositions.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide && x.PositionSize != 0);
                    if (childPosition == null)
                    {
                        // The exit-divergence pass above only ever looks at (symbol,side) pairs where the
                        // MASTER doesn't hold the position anymore - it never covers the opposite case: the
                        // Master still holds it, but the Child was closed independently on the exchange (e.g.
                        // a native TP/SL/Trailing-stop set directly there, or a manual close) - confirmed live
                        // on LaptopMK/Copy02, where this went undetected for hours until an unrelated Master
                        // exit event happened to trigger CopyTradeExecutor's own AlreadyFlatOnChild fallback.
                        // Detect and correct it right here instead, using the exact snapshots already fetched
                        // this sweep (no extra REST call) - pure DB bookkeeping, no order placed (there's
                        // nothing left to close), same low-risk posture as the "both sides flat" cleanup above.
                        //
                        // Only trades that were actually confirmed filled on the Child (ChildQty > 0) qualify -
                        // a freshly-bootstrapped "tracked but never yet entered" row (ChildQty == 0, awaiting
                        // manual/auto sync - see the untracked-Master-position bootstrap pass above) was never
                        // really open to begin with, so it isn't "closed independently", it's just not synced
                        // yet. Conflating the two incorrectly marked a brand-new bootstrap row Closed the very
                        // same sweep it was created (regression caught by
                        // ReconcileAllAsync_MasterHoldsUntrackedPosition_StillUntrackedOnSecondSweep_BootstrapsCopyTradeReflectingRealState).
                        if (masterPosition != null)
                        {
                            var everFilledTrades = symbolSideGroup.Where(x => x.ChildQty > 0).ToList();
                            if (everFilledTrades.Count > 0)
                            {
                                var closedIndependentlyJournal = new CopyJournal(db);
                                foreach (var trade in everFilledTrades)
                                {
                                    trade.Status = CopyTradeStatus.Closed;
                                    trade.ClosedAt = DateTime.UtcNow;
                                    trade.ClosedIndependentlyOfMaster = true;
                                    await closedIndependentlyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Warning, CopyJournalEventType.Closed,
                                        before: null, after: new { Reason = "AlreadyFlatOnChild" }, ct);
                                }
                                await db.SaveChangesAsync(ct);
                            }
                        }
                        continue; // Master also flat -> the exit-divergence pass above owns that case, nothing to do here
                    }

                    if (masterPosition == null)
                        continue; // Master doesn't (or no longer) hold this symbol/side - leave the Child's TP/SL untouched (an orphaned Child stays open with its own safety net intact, per the exit-divergence pass's "manual review" decision above, not stripped of TP/SL here)

                    if (desired.ChildEntryPrice == null || masterPosition.AverageOpenPrice is null or 0m)
                        continue; // can't translate a ratio yet (Child's own entry fill not confirmed, or Master's entry price unknown) - retry next sweep, same guard HandleTpSlEventAsync itself uses

                    // CopySyncCalculator.SplitUsdtQuotedSymbol, not childPosition.SharedSymbol?.X ?? "" directly -
                    // SharedSymbol isn't reliably populated by every exchange adapter (confirmed live: Bybit's
                    // GetPositionsAsync left it null here, which silently produced empty baseAsset/quoteAsset -
                    // every downstream CancelPositionTpSlAsync/GetPositionModeAsync call for this position then
                    // failed with Bybit's "missing symbol or settleCoin" on every single reconciliation sweep
                    // forever, no backoff, ~196k failed calls/day on a real account until the resulting log growth
                    // helped fill the disk and took SQL's transaction log down with it - see this method's own
                    // established use of the same helper a few lines up (masterPosition) for exactly this reason.
                    var (baseAsset, quoteAsset) = CopySyncCalculator.SplitUsdtQuotedSymbol(childPosition);
                    if (baseAsset.Length == 0)
                    {
                        _logger.LogWarning("PositionReconciliationService: could not resolve base/quote asset for group {GroupId} link {LinkId} symbol {Symbol} - skipping TP/SL reconciliation this sweep", group.Id, link.Id, symbol);
                        continue;
                    }

                    // Falls back to the link's own DefaultTpPct/DefaultSlPct (off the Child's own entry price -
                    // same formula CopyTradeExecutor.ApplyDefaultTpSlFallbackAsync used to set it originally)
                    // whenever the Master itself has no TP/SL for this side. Without this fallback, "desired"
                    // collapsed to null purely because the Master has none - which used to make this sweep
                    // erase the DB's TpPrice/SlPrice (ReconcileOneSideAsync's "keep truthful" write below) and,
                    // on any exchange whose GetPositionsAsync actually reports the Child's live TP/SL (Bybit -
                    // Bitget's position model never carries one, see BitgetPosition), then read that mismatch as
                    // "should have been cancelled" and CancelPositionTpSlAsync the Child's own independently-
                    // configured fallback protection within one sweep interval (default 15s) of it being set -
                    // confirmed live: a fresh DefaultTpPct/DefaultSlPct fallback was wiped from the DB (Bitget)
                    // or actively cancelled on the exchange (Bybit) almost immediately after being applied,
                    // defeating the whole feature. The Master's own TP/SL still always wins once it exists,
                    // per ApplyDefaultTpSlFallbackAsync's original contract - this only fills the gap left by a
                    // Master that never sets one at all, which the "always wins" comment never accounted for.
                    var isLong = positionSide != SharedPositionSide.Short;
                    var desiredTpPrice = TranslateMasterPriceToChild(masterPosition, MasterOrderClassifier.NormalizePrice(masterPosition.TakeProfitPrice), desired.ChildEntryPrice.Value)
                        ?? ComputeDefaultFallbackPrice(link.DefaultTpPct, desired.ChildEntryPrice.Value, isLong, isTakeProfit: true);
                    var desiredSlPrice = TranslateMasterPriceToChild(masterPosition, MasterOrderClassifier.NormalizePrice(masterPosition.StopLossPrice), desired.ChildEntryPrice.Value)
                        ?? ComputeDefaultFallbackPrice(link.DefaultSlPct, desired.ChildEntryPrice.Value, isLong, isTakeProfit: false);

                    // Same precision requirement as CopyTradeExecutor's identical calls (VolumeCalculator.
                    // RoundPriceToSymbolStepAsync's doc comment) - a translated/percentage price can carry more
                    // decimal scale than the Child symbol's real tick size, which some exchanges (Bitget) reject.
                    var cacheKey = $"{link.ChildAccount.Exchange}:{group.MasterTradingMode}";
                    if (desiredTpPrice != null)
                        desiredTpPrice = await _volumeCalculator.RoundPriceToSymbolStepAsync(childClient, cacheKey, baseAsset, quoteAsset, desiredTpPrice.Value, ct);
                    if (desiredSlPrice != null)
                        desiredSlPrice = await _volumeCalculator.RoundPriceToSymbolStepAsync(childClient, cacheKey, baseAsset, quoteAsset, desiredSlPrice.Value, ct);

                    // Trailing SL (opt-in via link.TrailingSlPct) - always wins over the master-ratio/
                    // DefaultSlPct value above whenever it's more protective, never the other way round. Tracks
                    // a monotonic high-water-mark (best price reached since entry) on the reference trade so it
                    // only ever tightens, even if price later pulls back - CopyTrade.TrailingHighWatermark is
                    // exactly the field scaffolded for this. Skipped entirely if the live price can't be read
                    // this sweep (retried next sweep, same posture as every other "missing data" skip above).
                    // Both candidates are rounded to the symbol's price step BEFORE this comparison, so
                    // whichever wins is already exchange-precision-safe - never compare a rounded value against
                    // a raw one, which could let an unrounded price slip through untouched.
                    if (link.TrailingSlPct != null)
                    {
                        var livePrice = await childClient.GetLastPriceAsync(baseAsset, quoteAsset, ct);
                        if (livePrice != null)
                        {
                            var watermark = desired.TrailingHighWatermark ?? desired.ChildEntryPrice.Value;
                            watermark = isLong ? Math.Max(watermark, livePrice.Value) : Math.Min(watermark, livePrice.Value);
                            if (watermark != desired.TrailingHighWatermark)
                                desired.TrailingHighWatermark = watermark;
                            desired.SlMode = CopyTradeSlMode.EngineManaged;

                            var trailingSlPrice = watermark * (1 + (isLong ? -1 : 1) * link.TrailingSlPct.Value / 100m);
                            trailingSlPrice = await _volumeCalculator.RoundPriceToSymbolStepAsync(childClient, cacheKey, baseAsset, quoteAsset, trailingSlPrice, ct);

                            desiredSlPrice = desiredSlPrice == null
                                ? trailingSlPrice
                                : isLong ? Math.Max(desiredSlPrice.Value, trailingSlPrice) : Math.Min(desiredSlPrice.Value, trailingSlPrice);
                        }
                    }

                    var childPositionMode = await childClient.GetPositionModeAsync(baseAsset, quoteAsset, ct);

                    await ReconcileOneSideAsync(group, link, symbolSideGroup, desiredTpPrice, childPosition.TakeProfitPrice, isTakeProfit: true, baseAsset, quoteAsset, childPositionMode, positionSide, db, ct);
                    await ReconcileOneSideAsync(group, link, symbolSideGroup, desiredSlPrice, childPosition.StopLossPrice, isTakeProfit: false, baseAsset, quoteAsset, childPositionMode, positionSide, db, ct);
                }
            }
        }

        /// <summary>Same absolute-to-ratio-relative-to-child-entry translation CopyTradeExecutor.HandleTpSlEventAsync uses. Returns null if the Master itself has no price set for this side (nothing to translate).</summary>
        private static decimal? TranslateMasterPriceToChild(SharedPosition masterPosition, decimal? normalizedMasterPrice, decimal childEntryPrice)
        {
            if (normalizedMasterPrice == null)
                return null;

            var ratio = (normalizedMasterPrice.Value - masterPosition.AverageOpenPrice!.Value) / masterPosition.AverageOpenPrice!.Value;
            return childEntryPrice * (1 + ratio);
        }

        /// <summary>Same "% of the Child's own entry price" formula CopyTradeExecutor.ApplyDefaultTpSlFallbackAsync
        /// uses to set the fallback in the first place - Long: TP above entry/SL below, Short: reversed. Returns
        /// null when the link doesn't have this side of the fallback configured at all.</summary>
        private static decimal? ComputeDefaultFallbackPrice(decimal? pct, decimal childEntryPrice, bool isLong, bool isTakeProfit)
        {
            if (pct == null)
                return null;

            var sign = isTakeProfit == isLong ? 1 : -1;
            return childEntryPrice * (1 + sign * pct.Value / 100m);
        }

        private async Task ReconcileOneSideAsync(CopyGroup group, CopyLink link, IEnumerable<CopyTrade> allTradesForSymbolEnumerable, decimal? desiredPrice, decimal? actualPrice, bool isTakeProfit, string baseAsset, string quoteAsset, SharedPositionMode positionMode, SharedPositionSide positionSide, TrackerContext db, CancellationToken ct)
        {
            var allTradesForSymbol = allTradesForSymbolEnumerable.ToList();
            var symbol = allTradesForSymbol[0].Symbol;

            // BUG FIX (reported live on LaptopMK, CoinTech02/Copy02): this used to write trade.TpPrice/SlPrice
            // = desiredPrice HERE, unconditionally, before either confirming the exchange already matched it
            // or attempting/confirming a correction below - so a failed CancelPositionTpSlAsync/
            // SetPositionTpSlAsync call (network blip, exchange rejection, etc.) still left the DB showing the
            // new "desired" state while the OLD state (a real, still-live SL order in the case that was
            // reported) remained untouched on the exchange. Deleting a link's DefaultSlPct made the DB show no
            // SL immediately, even though the real Bybit SL order was never actually cancelled. Every write to
            // trade.TpPrice/SlPrice below now happens only once the corresponding exchange state is actually
            // confirmed (either already matching, or a correction call just succeeded) - never speculatively.
            if (TpSlMatches(desiredPrice, actualPrice))
            {
                // Keep CopyTrade.TpPrice/SlPrice truthful even when nothing needs correcting on the exchange -
                // otherwise a value derived here would only ever reach the DB via the correction branches
                // below, leaving it permanently null (confusing on the dashboard, and HandleExitFilledAsync's
                // own best-effort TP/SL cleanup on a full close keys off this same field) despite everything
                // actually being in sync on the exchange itself. Safe to write desiredPrice as-is here -
                // TpSlMatches confirms it already equals the real, just-fetched actualPrice (within tolerance).
                foreach (var trade in allTradesForSymbol)
                {
                    if (isTakeProfit) trade.TpPrice = desiredPrice;
                    else trade.SlPrice = desiredPrice;
                }
                await db.SaveChangesAsync(ct);
                return;
            }

            var childClient = _clientFactory.Create(link.ChildAccount, group.MasterTradingMode, applySymbolMapping: true);
            var side = isTakeProfit ? "TP" : "SL";

            if (desiredPrice == null)
            {
                // Desired state is "no TP/SL" (the Master itself has none set for this side) but the Child
                // still has one live: most likely a prior CancelPositionTpSlAsync call in
                // HandleTpSlEventAsync failed and was only logged, not retried, until now.
                var cancelled = await childClient.CancelPositionTpSlAsync(baseAsset, quoteAsset, isTakeProfit, positionMode, positionSide, ct);
                if (!cancelled)
                {
                    // Cancel not confirmed - the DB must keep reflecting the real, still-live actualPrice, not
                    // the unconfirmed "no TP/SL" desired state (this is the exact bug being fixed here).
                    _logger.LogWarning("PositionReconciliationService: retry-cancel of Child {Side} failed for group {GroupId} link {LinkId} symbol {Symbol} side {PositionSide}", side, group.Id, link.Id, symbol, positionSide);
                    return;
                }

                // Cancel confirmed - now safe to record "no TP/SL" in the DB.
                foreach (var trade in allTradesForSymbol)
                {
                    if (isTakeProfit) trade.TpPrice = null;
                    else trade.SlPrice = null;
                }
                await db.SaveChangesAsync(ct);

                _logger.LogWarning("PositionReconciliationService: Child {Side} for group {GroupId} link {LinkId} symbol {Symbol} side {PositionSide} was set ({ActualPrice}) but should have been cancelled - corrected", side, group.Id, link.Id, symbol, positionSide, actualPrice);
                return;
            }

            // Desired price exists but doesn't match what's live on the Child (never applied - including the
            // confirmed-live gap where HandleTpSlEventAsync's own Set/Moved event fired before this CopyTrade
            // row even existed - drifted, or manually changed) - (re)apply it. Covers both "missing"
            // (actualPrice == null) and "wrong value".
            var setResult = await childClient.SetPositionTpSlAsync(baseAsset, quoteAsset, isTakeProfit, desiredPrice.Value, positionMode, positionSide, ct);
            if (!setResult.Success)
            {
                // Set not confirmed - same reasoning as the cancel-failed branch above: the DB must keep
                // reflecting the real, still-live actualPrice, not the unconfirmed desiredPrice.
                _logger.LogWarning("PositionReconciliationService: retry-set of Child {Side}={Price} failed for group {GroupId} link {LinkId} symbol {Symbol} side {PositionSide}: {Error}", side, desiredPrice, group.Id, link.Id, symbol, positionSide, setResult.Error?.Message);
                return;
            }

            foreach (var trade in allTradesForSymbol)
            {
                if (isTakeProfit) { trade.TpPrice = desiredPrice; trade.ChildTpOrderId = setResult.Data; }
                else { trade.SlPrice = desiredPrice; trade.ChildSlOrderId = setResult.Data; }
            }
            await db.SaveChangesAsync(ct);

            _logger.LogWarning("PositionReconciliationService: Child {Side} for group {GroupId} link {LinkId} symbol {Symbol} side {PositionSide} was {ActualPrice} but should have been {DesiredPrice} - corrected", side, group.Id, link.Id, symbol, positionSide, actualPrice, desiredPrice);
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
