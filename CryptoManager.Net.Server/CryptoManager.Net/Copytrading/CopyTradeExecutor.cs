using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Copytrading
{
    public enum SyncOutcome
    {
        AlreadyInSync,
        MasterHasNoPosition,
        Synced,
        OrderFailed
    }

    /// <summary>
    /// Executes a single CopyLink's reaction to a MasterEvent. Scoped (same lifetime as ICopyJournal/
    /// IAccountResolver) — CopyEngineService resolves a fresh instance (and fresh scope/TrackerContext)
    /// per link per event, isolating one link's DB/REST failure from the others in the same fan-out.
    /// Only ids are accepted from the caller (not loaded entities) — group/link are always re-fetched
    /// through this instance's own TrackerContext, avoiding cross-DbContext-scope entity usage.
    /// </summary>
    public class CopyTradeExecutor
    {
        private readonly TrackerContext _dbContext;
        private readonly ICopyJournal _copyJournal;
        private readonly IAccountResolver _accountResolver;
        private readonly IChildTradingClientFactory _clientFactory;
        private readonly VolumeCalculator _volumeCalculator;
        private readonly IConfiguration _configuration;
        private readonly ILogger<CopyTradeExecutor> _logger;
        private readonly PositionCloseNotifier _positionCloseNotifier;

        public CopyTradeExecutor(
            TrackerContext dbContext,
            ICopyJournal copyJournal,
            IAccountResolver accountResolver,
            IChildTradingClientFactory clientFactory,
            VolumeCalculator volumeCalculator,
            IConfiguration configuration,
            ILogger<CopyTradeExecutor> logger,
            PositionCloseNotifier positionCloseNotifier)
        {
            _dbContext = dbContext;
            _copyJournal = copyJournal;
            _accountResolver = accountResolver;
            _clientFactory = clientFactory;
            _volumeCalculator = volumeCalculator;
            _configuration = configuration;
            _logger = logger;
            _positionCloseNotifier = positionCloseNotifier;
        }

        public async Task HandleEntryFilledAsync(int groupId, int linkId, MasterEvent evt, bool isFollowupBuildout, CancellationToken ct)
        {
            var link = await _dbContext.CopyLinks.Include(x => x.CopyGroup).SingleOrDefaultAsync(x => x.Id == linkId, ct);
            if (link == null || !link.Enabled)
                return;

            // Unlike Enabled=false (checked above), CopyingStopped only blocks new/enlarging entries - it
            // deliberately does NOT gate HandleExitFilledAsync/HandleTpSlEventAsync (separate methods, not
            // touched by this flag at all), so an already-open position still winds down naturally via the
            // Master's own future exits instead of being left unmanaged. Set by EquityGuardService (never
            // auto-cleared) or manually via the "stop copying" toggle.
            if (link.CopyingStopped)
                return;

            var group = link.CopyGroup;

            // Synthetic reconciliation pings (ExchangeOrderId prefixed "reconcile-autorecovery|" - see
            // PositionReconciliationService.TryOpportunisticAutomaticRecoveryAsync) are periodic "please
            // re-check the live Master/Child divergence right now" signals, not one-time fill events - handled
            // via this dedicated path that never does the (CopyLinkId, MasterOrderId) CopyTrade lookup below.
            // That lookup/duplicate-guard exists to stop a REAL exchange fill being processed twice; applying
            // it to a reconciliation ping was actively wrong, for two reasons found live on 2026-08-07:
            // 1) the ping's stable id (based on Master's CURRENT position size) can collide with an old,
            //    unrelated, terminally-Rejected row from a completely different code path (e.g. a
            //    MinOrderSize rejection recorded when this link/symbol was first bootstrapped) while the
            //    position's actual, currently-open CopyTrade row lives under a totally different
            //    MasterOrderId (a BOOTSTRAP-... id, or a real fill's own id) - the lookup finds the wrong,
            //    dead row and the ping gets silently discarded as a "duplicate" of something it has nothing
            //    to do with. Confirmed live: TRXUSDT/DOGEUSDT/NOTUSDT/etc. kept being re-published as
            //    "favorable" every sweep yet never actually synced, because the lookup kept hitting a Rejected
            //    row from 2026-08-01 instead of the real, currently-open position.
            // 2) even when the lookup DID find the right, currently-open row (Status=Copied), a successful
            //    EvaluateAutomaticRecoveryAsync below unconditionally overwrote that row's Status to Rejected,
            //    corrupting the bookkeeping HandleExitFilledAsync/HandleTpSlEventAsync and the dashboard rely
            //    on to find open positions.
            // EvaluateAutomaticRecoveryAsync (and SyncChildToMasterAsync beneath it) never needed a CopyTrade
            // lookup in the first place - both work entirely off LIVE exchange positions, and
            // SyncChildToMasterAsync finds/updates the correct currently-open row itself, by (link, symbol,
            // side, Status=Copied), completely independent of whatever id triggered the call - so skipping the
            // lookup here doesn't lose any bookkeeping, it just stops using the wrong key to look it up.
            if (evt.ExchangeOrderId.StartsWith("reconcile-autorecovery|", StringComparison.Ordinal))
            {
                if (link.RequiresManualSync && link.OutOfSyncRecoveryMode == CopyLinkRecoveryMode.Automatic)
                {
                    var isBlockedForTopUp = await _dbContext.CopyLinkSymbolBlocks.AnyAsync(x => x.CopyLinkId == link.Id && x.Symbol == evt.Symbol && x.PositionSide == evt.PositionSide, ct);
                    if (!isBlockedForTopUp)
                        await EvaluateAutomaticRecoveryAsync(group, link, evt, ct);
                }
                return;
            }

            var trade = await _dbContext.CopyTrades.SingleOrDefaultAsync(x => x.CopyLinkId == link.Id && x.MasterOrderId == evt.ExchangeOrderId, ct);
            if (trade != null && trade.Status != CopyTradeStatus.Pending)
            {
                // Already-finished trade for this exact master order — a redelivered/duplicate event.
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { Reason = "DuplicateEvent" }, ct);
                return;
            }

            // Long opens via Buy, Short opens via Sell - see MasterEvent.PositionSide's doc comment.
            var entrySide = evt.PositionSide == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;

            if (trade == null)
            {
                var masterTradeId = await new MasterTradeTracker(_dbContext).FindOrCreateOpenMasterTradeIdAsync(
                    group.Id, evt.Symbol, evt.PositionSide, evt.BaseAsset, evt.QuoteAsset, evt.Qty, evt.Price, ct);

                trade = new CopyTrade
                {
                    CopyLinkId = link.Id,
                    MasterOrderId = evt.ExchangeOrderId,
                    MasterTradeId = masterTradeId,
                    Symbol = evt.Symbol,
                    BaseAsset = evt.BaseAsset,
                    QuoteAsset = evt.QuoteAsset,
                    Side = entrySide,
                    MasterQty = evt.Qty,
                    MasterEntryPrice = evt.Price,
                    Status = CopyTradeStatus.Pending,
                    CreatedAt = DateTime.UtcNow
                };
                _dbContext.CopyTrades.Add(trade);
                try
                {
                    await _dbContext.SaveChangesAsync(ct);
                }
                catch (DbUpdateException)
                {
                    // Unique index (CopyLinkId, MasterOrderId) race — another instance/thread already claimed this event.
                    await _copyJournal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { evt.ExchangeOrderId, Reason = "DuplicateEventRace" }, ct);
                    return;
                }
            }

            // Per-position equivalent of link.CopyingStopped ("stop copying just this coin") - a row's mere
            // existence for this exact (link, symbol, side) blocks new/enlarging entries, same posture as
            // CopyingStopped in either Mode (SoftStop or Paused both reject entries identically - they only
            // differ on exits/TP-SL, see GetSymbolStopModeAsync's doc comment). Checked before
            // RequiresManualSync since both are independent reasons to reject and this one is cheaper (no
            // automatic-recovery evaluation needed).
            var symbolStopMode = await GetSymbolStopModeAsync(link.Id, evt.Symbol, evt.PositionSide, ct);
            if (symbolStopMode != null)
            {
                trade.Status = CopyTradeStatus.Rejected;
                trade.RejectReasonCode = "SymbolCopyingStopped";
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode }, ct);
                await _dbContext.SaveChangesAsync(ct);
                return;
            }

            if (link.RequiresManualSync)
            {
                // Only new/enlarging entries are blocked while this link is flagged out of sync -
                // HandleExitFilledAsync/HandleTpSlEventAsync never check this flag, so exits and TP/SL
                // safety events always keep running (explicit safety requirement: copying must never
                // itself create/enlarge a position at a stale, possibly-far-off entry point, but must
                // never block loss-avoidance/profit-taking either). See
                // PositionReconciliationService.ReconcileSyncStatusAsync for where this flag is set/cleared.
                //
                // Automatic mode gets one more chance before falling back to the same rejection: see
                // EvaluateAutomaticRecoveryAsync for the exact price-improvement rule. Manual mode (the
                // default) skips straight to rejecting, unchanged from before this branch existed.
                if (link.OutOfSyncRecoveryMode == CopyLinkRecoveryMode.Automatic && await EvaluateAutomaticRecoveryAsync(group, link, evt, ct))
                {
                    trade.Status = CopyTradeStatus.Rejected;
                    trade.RejectReasonCode = "AutoRecoverySynced";
                    // Recomputed rather than threaded through EvaluateAutomaticRecoveryAsync's return value -
                    // a pure function of link.RequiresManualSyncSince/now, a few milliseconds of drift between
                    // the gate's own check and this journal write doesn't matter for an audit-trail field.
                    var toleratedWorsePctUsed = ComputeConfiguredAutoRecoveryTolerancePct(link);
                    await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode, ToleratedWorsePctUsed = toleratedWorsePctUsed }, ct);
                    await _dbContext.SaveChangesAsync(ct);
                    return;
                }

                trade.Status = CopyTradeStatus.Rejected;
                trade.RejectReasonCode = link.OutOfSyncRecoveryMode == CopyLinkRecoveryMode.Automatic ? "AutoRecoveryWaitingForBetterPrice" : "ManualSyncRequired";
                // Info, not Warning - this fires again on every single Master entry attempt for as long as
                // the link stays out of sync, not just once. Still fully visible in the group's History view;
                // just no longer auto-forwarded to Telegram by CopyJournalTelegramDecorator, which used to
                // re-alert on every repeat (confirmed live as the actual spam source). The group-level
                // Green/Yellow/Red transition alert (PositionReconciliationService.UpdateTelegramSyncSeverityAsync)
                // now owns "out of sync" Telegram alerting, fired exactly once per real severity change.
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode }, ct);
                await _dbContext.SaveChangesAsync(ct);
                return;
            }

            if (await CheckAndApplyDailyLimitBrakeAsync(group, link, trade, ct))
                return;

            if (await CheckAndApplyRuleEvaluationAsync(group, link, trade, evt, ct))
                return;

            await PlaceEntryOrderAsync(group, link, trade, evt, entrySide, isFollowupBuildout, ct);
        }

        /// <summary>
        /// Looks up the CopyLinkSymbolBlock row (if any) for this exact (link, symbol, side) - null means
        /// Active (no block, everything copied normally). SoftStop and Paused both block new/enlarging
        /// entries and mirrored pending entry orders identically; they only diverge on exits (SoftStop still
        /// mirrors Close/PartialClose, Paused mirrors nothing) and TP/SL (skipped in both modes - see
        /// HandleExitFilledAsync/HandleTpSlEventAsync).
        /// </summary>
        private async Task<CopySymbolStopMode?> GetSymbolStopModeAsync(int linkId, string symbol, SharedPositionSide side, CancellationToken ct)
        {
            var block = await _dbContext.CopyLinkSymbolBlocks
                .Where(x => x.CopyLinkId == linkId && x.Symbol == symbol && x.PositionSide == side)
                .Select(x => (CopySymbolStopMode?)x.Mode)
                .SingleOrDefaultAsync(ct);
            return block;
        }

        /// <summary>
        /// Places (or resumes) the Child's entry order for an already-accepted trade (past every reject
        /// gate - symbol block, RequiresManualSync, daily limit, copy-rules) and drives it through to a
        /// fill/Copied status. Extracted out of HandleEntryFilledAsync so CopyTradeExecutor.
        /// ForceCopyRejectedTradeAsync can place the exact same order for a previously rule-rejected trade,
        /// skipping straight past rule evaluation (the whole point of a manual Force-Copy override) without
        /// duplicating any of this logic.
        /// </summary>
        private async Task PlaceEntryOrderAsync(CopyGroup group, CopyLink link, CopyTrade trade, MasterEvent evt, SharedOrderSide entrySide, bool isFollowupBuildout, CancellationToken ct)
        {
            var childAccount = await _accountResolver.ResolveAsync(group.UserId, link.ChildAccountId, ct);
            if (childAccount == null)
            {
                _logger.LogError("CopyTradeExecutor: child account {AccountId} not found for link {LinkId}", link.ChildAccountId, link.Id);
                trade.Status = CopyTradeStatus.Error;
                trade.RejectReasonCode = "ChildAccountNotFound";
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Error, CopyJournalEventType.Error, before: null, after: new { trade.RejectReasonCode }, ct);
                await _dbContext.SaveChangesAsync(ct);
                return;
            }

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode, applySymbolMapping: true);
            var cacheKey = $"{childAccount.Exchange}:{group.MasterTradingMode}";
            // Null for a OneWay account/symbol (exchange infers everything from side/reduceOnly alone), the
            // actual Long/Short side for a Hedge one (Long and Short are independent positions there - see
            // IChildTradingClient.GetPositionModeAsync's doc comment). Resolved once and reused for both the
            // initial placement and the race-escalation replacement below.
            var orderPositionSide = await ResolveOrderPositionSideAsync(childClient, evt.BaseAsset, evt.QuoteAsset, evt.PositionSide, ct);

            // Same OneWay-vs-Hedge conflict guarded in SyncChildToMasterAsync (see its comment there): a
            // OneWay Child has a single slot per symbol, so entering this side while the Child already
            // holds an independent opposite-side position would net against/close it instead of opening a
            // second, independent one. Only checked for a genuinely fresh placement (not the resumed-after-
            // crash branch below, where the order was already placed in an earlier run and it's too late to
            // refuse).
            if (orderPositionSide == null && trade.ChildEntryOrderId == null)
            {
                var oppositeSide = evt.PositionSide == SharedPositionSide.Long ? SharedPositionSide.Short : SharedPositionSide.Long;
                var existingChildPositions = await childClient.GetPositionsAsync(ct);
                var hasOppositeChildPosition = existingChildPositions.Any(x => x.Symbol.Equals(evt.Symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == oppositeSide && x.PositionSize != 0);
                if (hasOppositeChildPosition)
                {
                    // Only attempted here (not for every entry, unlike SyncChildToMasterAsync's manual sync)
                    // to keep the common case - no conflicting position - fast. Bybit generally rejects a
                    // mode switch while any position is open on the symbol, so this will typically still
                    // fail given the opposite-side position that triggered this branch in the first place -
                    // attempted anyway since it's cheap here and costs nothing if it fails.
                    if (await childClient.TrySetHedgeModeAsync(evt.BaseAsset, evt.QuoteAsset, ct))
                    {
                        orderPositionSide = evt.PositionSide;
                    }
                    else
                    {
                        trade.Status = CopyTradeStatus.Rejected;
                        trade.RejectReasonCode = "ChildAccountNotInHedgeMode";
                        await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Error, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode, ExistingChildSide = oppositeSide }, ct);
                        await _dbContext.SaveChangesAsync(ct);
                        return;
                    }
                }
            }

            // Also true when this row was created by HandleEntryOrderPlacedAsync (Prompt 2.4) with a mirrored
            // Limit order already placed - distinguishes "reused, possibly still-open Limit order" from
            // "freshly placed Market order" below, used after the poll to decide whether escalating is safe.
            var wasResumedFromExistingOrder = trade.ChildEntryOrderId != null;

            string orderId;
            if (trade.ChildEntryOrderId != null)
            {
                // Resuming after a crash that happened after the order was placed and durably recorded
                // (see below) but before the fill-poll/Copied status was reached — reuse trade.ChildQty
                // as-is, do NOT recompute volume (symbol rules could have changed between attempts, and
                // recomputing would risk a ChildQty mismatch against the order actually placed).
                orderId = trade.ChildEntryOrderId;
                // evt.Price is the Master's confirmed fill price - more accurate than whatever price was
                // tracked when this row was created (a Limit order's placement/last-amend price, from
                // HandleEntryOrderPlacedAsync/HandleEntryOrderMovedAsync, Prompt 2.4).
                trade.MasterEntryPrice = evt.Price;
            }
            else
            {
                var volumeResult = await _volumeCalculator.CalculateAsync(childClient, cacheKey, evt.BaseAsset, evt.QuoteAsset, evt.Qty, link.Factor, evt.Price, ct);
                if (volumeResult.RejectCode != null)
                {
                    trade.Status = CopyTradeStatus.Rejected;
                    trade.RejectReasonCode = volumeResult.RejectCode.ToString();
                    await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode }, ct);
                    await _dbContext.SaveChangesAsync(ct);
                    return;
                }

                var childQty = volumeResult.ChildQty!.Value;
                var clientOrderId = CopyOrderIds.Build(link.Id, CopyOrderTag.Entry, trade.Id);

                // Restart-idempotency: check whether this exact order was already placed on the exchange
                // (crash occurred after placement, before we durably recorded it below).
                var openOrders = await childClient.GetOpenOrdersAsync(evt.BaseAsset, evt.QuoteAsset, ct);
                var existing = openOrders.FirstOrDefault(x => x.ClientOrderId == clientOrderId);
                if (existing != null)
                {
                    orderId = existing.OrderId;
                }
                else
                {
                    await TryApplyMaxLeverageAsync(group, link, trade.Id, childClient, evt.Symbol, evt.BaseAsset, evt.QuoteAsset, evt.PositionSide, orderPositionSide, ct);
                    var placeResult = await childClient.PlaceMarketOrderAsync(evt.BaseAsset, evt.QuoteAsset, entrySide, childQty, clientOrderId, evt.Price, reduceOnly: false, orderPositionSide, ct);
                    if (!placeResult.Success)
                    {
                        trade.Status = CopyTradeStatus.Error;
                        trade.RejectReasonCode = placeResult.Error?.ErrorCode ?? "PlaceOrderFailed";
                        await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Error, CopyJournalEventType.Error, before: null, after: new { trade.RejectReasonCode, Message = placeResult.Error?.Message }, ct);
                        await _dbContext.SaveChangesAsync(ct);
                        return;
                    }
                    orderId = placeResult.Data!;
                }

                trade.ChildEntryOrderId = orderId;
                trade.ChildQty = childQty;
                // Durably record "order is placed" before polling for the fill, so a crash mid-poll still
                // leaves an unambiguous state to resume from (the branch above).
                await _dbContext.SaveChangesAsync(ct);
            }

            var fillPrice = await PollForFillAsync(childClient, evt.BaseAsset, evt.QuoteAsset, orderId, ct);

            if (fillPrice == null && wasResumedFromExistingOrder)
            {
                // The reused order is either (a) a Market order from a normal crash-restart - ambiguous
                // whether it already filled, where cancelling/retrying is exactly the double-execution risk
                // the idempotency design exists to avoid (falls through to "still settling" below, unchanged
                // from before), or (b) a mirrored entry Limit order (Prompt 2.4, HandleEntryOrderPlacedAsync)
                // that is genuinely still open because the Master's own order filled first - unlike (a), this
                // is unambiguous: a still-open Limit order can safely be cancelled and replaced with a Market
                // order to guarantee the Child actually gets the position instead of leaving it to chance
                // (the Master-vs-Child fill race the prompt calls out). Ask the exchange which case this is -
                // don't infer it from local state.
                var currentOrder = await childClient.GetOrderAsync(evt.BaseAsset, evt.QuoteAsset, orderId, ct);
                if (currentOrder?.Type == SharedOrderType.Limit && currentOrder.Status == SharedOrderStatus.Open)
                {
                    await childClient.CancelOrderAsync(evt.BaseAsset, evt.QuoteAsset, orderId, ct);

                    // Durably record the escalation attempt (new ClientOrderId revision) before placing, so a
                    // crash between cancel and place resumes deterministically on restart.
                    trade.EntryAmendCount++;
                    await _dbContext.SaveChangesAsync(ct);

                    var marketClientOrderId = CopyOrderIds.Build(link.Id, CopyOrderTag.Entry, trade.Id, revision: trade.EntryAmendCount);
                    var escalationResult = await childClient.PlaceMarketOrderAsync(evt.BaseAsset, evt.QuoteAsset, entrySide, trade.ChildQty, marketClientOrderId, evt.Price, reduceOnly: false, orderPositionSide, ct);
                    if (!escalationResult.Success)
                    {
                        trade.Status = CopyTradeStatus.Error;
                        trade.RejectReasonCode = escalationResult.Error?.ErrorCode ?? "RaceEscalationPlaceFailed";
                        await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Error, CopyJournalEventType.Error,
                            before: null, after: new { trade.RejectReasonCode, Message = escalationResult.Error?.Message }, ct);
                        await _dbContext.SaveChangesAsync(ct);
                        return;
                    }

                    orderId = escalationResult.Data!;
                    trade.ChildEntryOrderId = orderId;
                    await _dbContext.SaveChangesAsync(ct);
                    fillPrice = await PollForFillAsync(childClient, evt.BaseAsset, evt.QuoteAsset, orderId, ct);
                }
            }

            trade.Status = CopyTradeStatus.Copied;
            if (fillPrice != null)
            {
                trade.ChildEntryPrice = fillPrice;
                var slippagePct = trade.MasterEntryPrice == 0 ? 0m : (fillPrice.Value - trade.MasterEntryPrice) / trade.MasterEntryPrice * 100m;
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Copied,
                    before: null, after: new { trade.ChildQty, ChildEntryPrice = fillPrice, SlippagePct = slippagePct, IsFollowupBuildout = isFollowupBuildout }, ct);

                // Only for a brand-new position (not a followup buildout adding to one already opened - and
                // therefore already protected - moments earlier in the same aggregation window) - see
                // ApplyDefaultTpSlFallbackAsync's own doc comment for why Master's later TP/SL always wins.
                if (!isFollowupBuildout)
                    await ApplyDefaultTpSlFallbackAsync(group, link, trade, evt, childClient, cacheKey, orderPositionSide, fillPrice.Value, ct);
            }
            else
            {
                // Order was accepted by the exchange; not (yet) confirmed Filled within the poll window is
                // treated as "still settling", not a failure — retrying/cancelling a possibly-already-filled
                // market order is exactly the double-execution risk the idempotency design exists to avoid.
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Warning, CopyJournalEventType.Copied,
                    before: null, after: new { trade.ChildQty, ChildEntryPrice = (decimal?)null, Note = "Fill price not confirmed within poll window", IsFollowupBuildout = isFollowupBuildout }, ct);
            }

            await _dbContext.SaveChangesAsync(ct);
        }

        /// <summary>
        /// Sets an immediate TP/SL on the Child's just-filled position from CopyLink.DefaultTpPct/DefaultSlPct
        /// (a percentage of the Child's own entry price, not the Master's) - the position is protected from
        /// the first moment instead of only once/if the Master itself later sets its own TP/SL (HandleTpSlEventAsync,
        /// which unconditionally overwrites trade.TpPrice/SlPrice and the exchange-side value when it fires, so
        /// Master always wins regardless of run order - this is purely a gap-filler for "no Master TP/SL yet").
        /// Skipped for Spot (no position TP/SL concept - see HandleTpSlEventAsync's identical guard) and when
        /// neither link field is configured. Best-effort: a failure here is logged but never fails the entry
        /// itself, matching HandleTpSlEventAsync's own failure handling.
        /// </summary>
        private async Task ApplyDefaultTpSlFallbackAsync(CopyGroup group, CopyLink link, CopyTrade trade, MasterEvent evt, IChildTradingClient childClient, string cacheKey, SharedPositionSide? orderPositionSide, decimal childEntryPrice, CancellationToken ct)
        {
            if (group.MasterTradingMode == TradingMode.Spot)
                return;
            if (link.DefaultTpPct == null && link.DefaultSlPct == null)
                return;

            var positionMode = orderPositionSide == null ? SharedPositionMode.OneWay : SharedPositionMode.HedgeMode;
            // Long: TP above entry, SL below. Short: TP below entry, SL above.
            var isLong = evt.PositionSide != SharedPositionSide.Short;

            if (link.DefaultTpPct != null)
            {
                var rawTpPrice = childEntryPrice * (1 + (isLong ? 1 : -1) * link.DefaultTpPct.Value / 100m);
                // Plain decimal percentage math preserves the combined operand scale rather than the symbol's
                // real price precision (e.g. a 5-decimal entry price can produce a 7+-decimal result) - round
                // to the Child exchange's own price step before sending, or some exchanges reject it outright
                // (confirmed live against Bitget: "[40808] ... trigger price checkBDScale error" - see
                // VolumeCalculator.RoundPriceToSymbolStepAsync's own doc comment for the full story).
                var tpPrice = await _volumeCalculator.RoundPriceToSymbolStepAsync(childClient, cacheKey, evt.BaseAsset, evt.QuoteAsset, rawTpPrice, ct);
                var result = await childClient.SetPositionTpSlAsync(evt.BaseAsset, evt.QuoteAsset, isTakeProfit: true, tpPrice, positionMode, evt.PositionSide, ct);
                if (result.Success)
                {
                    trade.TpPrice = tpPrice;
                    trade.ChildTpOrderId = result.Data;
                    await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.TpSlSynced,
                        before: null, after: new { Side = "TP", Source = "DefaultFallback", ChildEntryPrice = childEntryPrice, ChildPrice = tpPrice, link.DefaultTpPct }, ct);
                }
                else
                {
                    _logger.LogWarning("CopyTradeExecutor: failed to set default TP fallback for link {LinkId} symbol {Symbol}: {Error}", link.Id, evt.Symbol, result.Error?.Message);
                }
            }

            if (link.DefaultSlPct != null)
            {
                var rawSlPrice = childEntryPrice * (1 - (isLong ? 1 : -1) * link.DefaultSlPct.Value / 100m);
                var slPrice = await _volumeCalculator.RoundPriceToSymbolStepAsync(childClient, cacheKey, evt.BaseAsset, evt.QuoteAsset, rawSlPrice, ct);
                var result = await childClient.SetPositionTpSlAsync(evt.BaseAsset, evt.QuoteAsset, isTakeProfit: false, slPrice, positionMode, evt.PositionSide, ct);
                if (result.Success)
                {
                    trade.SlPrice = slPrice;
                    trade.ChildSlOrderId = result.Data;
                    await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.TpSlSynced,
                        before: null, after: new { Side = "SL", Source = "DefaultFallback", ChildEntryPrice = childEntryPrice, ChildPrice = slPrice, link.DefaultSlPct }, ct);
                }
                else
                {
                    _logger.LogWarning("CopyTradeExecutor: failed to set default SL fallback for link {LinkId} symbol {Symbol}: {Error}", link.Id, evt.Symbol, result.Error?.Message);
                }
            }
        }

        /// <summary>
        /// Applies CopyLink.MaxLeverage (if configured) to the Child right before a brand-new entry is placed
        /// - a no-op for Spot links or when MaxLeverage is unset (today's behavior, zero extra calls for the
        /// vast majority of existing/default links). Reads the Master's own current leverage for this exact
        /// (symbol, side) via a fresh GetPositionsAsync against the Master account (SharedPosition.Leverage -
        /// the same field already trusted for display elsewhere), then applies min(Master, configured cap).
        /// Best-effort like ApplyDefaultTpSlFallbackAsync above: a failure here (most commonly the exchange
        /// rejecting a leverage change while a position is already open on that symbol - even the opposite
        /// side, e.g. Bybit sharing leverage per-symbol rather than per-side - confirmed live: a pre-existing
        /// opposite-side position silently kept a fresh entry at the exchange's already-active leverage
        /// instead of the configured one) is journaled (Warning) but never blocks the copy trade - the entry
        /// still proceeds at whatever leverage ends up active.
        /// Takes primitive symbol/side fields plus an optional CopyTradeId rather than a MasterEvent/CopyTrade
        /// so SyncChildToMasterAsync (which only resolves its CopyTrade row well after the order is placed -
        /// see its own doc comment on not restructuring that already-hardened method) can call this too,
        /// consistent with how its other journal entries already tolerate a null CopyTradeId.
        /// </summary>
        private async Task TryApplyMaxLeverageAsync(CopyGroup group, CopyLink link, int? copyTradeId, IChildTradingClient childClient, string symbol, string baseAsset, string quoteAsset, SharedPositionSide positionSide, SharedPositionSide? orderPositionSide, CancellationToken ct)
        {
            if (link.MaxLeverage == null || group.MasterTradingMode == TradingMode.Spot)
                return;

            decimal? masterLeverage = null;
            try
            {
                var masterAccount = await _accountResolver.ResolveAsync(group.UserId, group.MasterAccountId, ct);
                if (masterAccount != null)
                {
                    var masterClient = _clientFactory.Create(masterAccount, group.MasterTradingMode);
                    var masterPositions = await masterClient.GetPositionsAsync(ct);
                    masterLeverage = masterPositions.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide)?.Leverage;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "CopyTradeExecutor: failed to read Master leverage for link {LinkId} symbol {Symbol} - falling back to the configured cap", link.Id, symbol);
            }

            var desiredLeverage = ResolveDesiredLeverage(link.MaxLeverage.Value, masterLeverage);

            var result = await childClient.SetLeverageAsync(baseAsset, quoteAsset, desiredLeverage, orderPositionSide, ct);
            if (!result.Success)
            {
                _logger.LogWarning("CopyTradeExecutor: failed to set leverage {Leverage} for link {LinkId} symbol {Symbol}: {Error}", desiredLeverage, link.Id, symbol, result.Error?.Message);
                await _copyJournal.LogAsync(group.UserId, group.Id, copyTradeId, CopyJournalLevel.Warning, CopyJournalEventType.LeverageSetFailed,
                    before: null, after: new { DesiredLeverage = desiredLeverage, MasterLeverage = masterLeverage, link.MaxLeverage, Symbol = symbol, PositionSide = positionSide, Message = result.Error?.Message }, ct);
            }
        }

        /// <summary>
        /// Pure leverage-selection rule: the Child copies the Master's own leverage unless it exceeds the
        /// configured cap, in which case the cap wins - a lower Master leverage is copied verbatim, never
        /// raised up to the cap. Falls back to the cap outright if the Master's leverage couldn't be read
        /// (fails closed - never risks exceeding what the user configured).
        /// </summary>
        public static decimal ResolveDesiredLeverage(decimal configuredMax, decimal? masterLeverage)
            => masterLeverage != null ? Math.Min(masterLeverage.Value, configuredMax) : configuredMax;

        /// <summary>
        /// Handles a Master exit fill, which may only be a PARTIAL close of the Master's position (e.g. the
        /// Master closes 50%) - evt.Qty is exactly what the Master's own reduce-only order filled, not
        /// necessarily the whole tracked position. Allocated across open trades oldest-first (FIFO); a trade
        /// that isn't being fully closed by this allocation has its MasterQty/ChildQty reduced proportionally
        /// and stays open (Status Copied) instead of being closed outright - previously this method always
        /// closed the *entire* tracked CopyTrade regardless of how much the Master actually closed, which
        /// meant a 50% Master close fully closed the Child (confirmed live).
        /// </summary>
        public async Task HandleExitFilledAsync(int groupId, int linkId, MasterEvent evt, CancellationToken ct)
        {
            var link = await _dbContext.CopyLinks.Include(x => x.CopyGroup).SingleOrDefaultAsync(x => x.Id == linkId, ct);
            if (link == null || !link.Enabled)
                return;

            var group = link.CopyGroup;

            // Side-filtered: in Hedge mode a symbol can have independent Long AND Short CopyTrade rows open
            // at once (accounts confirmed to run Hedge mode both Master- and Child-side - see IMPROVEMENTS.md).
            // evt.PositionSide identifies which one this exit actually closes; grabbing every Copied row for
            // the symbol regardless of side would incorrectly also touch the OTHER, unrelated side's position.
            var exitedEntrySide = evt.PositionSide == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;
            var openTrades = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == link.Id && x.Symbol == evt.Symbol && x.Status == CopyTradeStatus.Copied && x.Side == exitedEntrySide)
                .OrderBy(x => x.CreatedAt)
                .ToListAsync(ct);
            if (openTrades.Count == 0)
                return; // normal no-op: nothing open on this child for this symbol/side (link added after entry, or entry was rejected)

            // Paused (not SoftStop) also blocks exits - the one deliberate difference from link-wide
            // CopyingStopped, which never gates exits at all. SoftStop keeps letting an existing position
            // wind down via Close/PartialClose (unchanged); Paused means nothing is mirrored for this
            // position anymore, not even a close.
            var symbolStopMode = await GetSymbolStopModeAsync(link.Id, evt.Symbol, evt.PositionSide, ct);
            if (symbolStopMode == CopySymbolStopMode.Paused)
            {
                await _copyJournal.LogAsync(group.UserId, group.Id, openTrades[0].Id, CopyJournalLevel.Info, CopyJournalEventType.ExitSkippedSymbolPaused, before: null, after: new { evt.Symbol, evt.PositionSide }, ct);
                return;
            }

            var childAccount = await _accountResolver.ResolveAsync(group.UserId, link.ChildAccountId, ct);
            if (childAccount == null)
            {
                _logger.LogError("CopyTradeExecutor: child account {AccountId} not found for link {LinkId}", link.ChildAccountId, link.Id);
                return;
            }

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode, applySymbolMapping: true);
            var cacheKey = $"{childAccount.Exchange}:{group.MasterTradingMode}";
            var orderPositionSide = await ResolveOrderPositionSideAsync(childClient, evt.BaseAsset, evt.QuoteAsset, evt.PositionSide, ct);
            var positionMode = orderPositionSide == null ? SharedPositionMode.OneWay : SharedPositionMode.HedgeMode;

            var remainingMasterQtyToClose = evt.Qty;

            foreach (var trade in openTrades)
            {
                if (remainingMasterQtyToClose <= 0m)
                    break;

                var masterQtyForTrade = Math.Min(trade.MasterQty, remainingMasterQtyToClose);
                if (masterQtyForTrade <= 0m)
                    continue;

                remainingMasterQtyToClose -= masterQtyForTrade;
                var isFullyClosingThisTrade = masterQtyForTrade >= trade.MasterQty;

                decimal childQtyForTrade;
                if (isFullyClosingThisTrade)
                {
                    // Close exactly what was actually recorded as bought/still open, not a recomputed
                    // fraction - avoids leaving exchange-side dust from rounding drift.
                    childQtyForTrade = trade.ChildQty;
                }
                else
                {
                    var rawChildQty = trade.ChildQty * (masterQtyForTrade / trade.MasterQty);
                    childQtyForTrade = await _volumeCalculator.RoundToSymbolStepAsync(childClient, cacheKey, evt.BaseAsset, evt.QuoteAsset, rawChildQty, ct);
                    if (childQtyForTrade <= 0m)
                    {
                        // Rounds down to nothing to close yet on the Child - record the Master-side
                        // reduction and wait for a later partial (or the final full) close to push the
                        // remaining amount over the exchange's minimum step.
                        trade.MasterQty -= masterQtyForTrade;
                        continue;
                    }
                }

                // Best-effort TP/SL cleanup — defensive only, never fail the close over this. Most exchanges
                // (Bybit included) clear a position's own TP/SL automatically once the position itself is
                // closed, but this covers the ones that don't and clears our own bookkeeping either way.
                // Only on a FULL close — a partial close should leave the Child's existing TP/SL in place,
                // it's still valid for the remaining position. Position-based (Prompt 2.3's
                // SetPositionTpSlAsync/CancelPositionTpSlAsync), gated on TpPrice/SlPrice — NOT the old
                // CancelOrderAsync(ChildTpOrderId) call this used to be: for exchanges like Bybit whose TP/SL
                // isn't a separate order, ChildTpOrderId is an empty string (see
                // SdkChildTradingClient.SetPositionTpSlAsync), so CancelOrderAsync would silently do nothing.
                // Skipped implicitly for Spot - HandleTpSlEventAsync never sets TpPrice/SlPrice there.
                if (isFullyClosingThisTrade)
                {
                    if (trade.TpPrice != null)
                    {
                        try { await childClient.CancelPositionTpSlAsync(evt.BaseAsset, evt.QuoteAsset, isTakeProfit: true, positionMode, evt.PositionSide, ct); }
                        catch (Exception ex) { _logger.LogWarning(ex, "Failed to cancel child TP for trade {TradeId}", trade.Id); }
                    }
                    if (trade.SlPrice != null)
                    {
                        try { await childClient.CancelPositionTpSlAsync(evt.BaseAsset, evt.QuoteAsset, isTakeProfit: false, positionMode, evt.PositionSide, ct); }
                        catch (Exception ex) { _logger.LogWarning(ex, "Failed to cancel child SL for trade {TradeId}", trade.Id); }
                    }
                }

                // A trade can be closed across multiple exit events (repeated partial closes) - each needs
                // its own ClientOrderId, same reasoning/mechanism as EntryAmendCount for entry replacements.
                // Durably record the attempt before placing, so a crash mid-attempt resumes deterministically.
                trade.ExitAttemptCount++;
                await _dbContext.SaveChangesAsync(ct);

                var clientOrderId = CopyOrderIds.Build(link.Id, CopyOrderTag.Exit, trade.Id, revision: trade.ExitAttemptCount);
                var openOrders = await childClient.GetOpenOrdersAsync(evt.BaseAsset, evt.QuoteAsset, ct);
                var existing = openOrders.FirstOrDefault(x => x.ClientOrderId == clientOrderId);

                string orderId;
                if (existing != null)
                {
                    orderId = existing.OrderId;
                }
                else
                {
                    // reduceOnly: true is the critical safety net here - if childQtyForTrade is ever even
                    // slightly off from what's actually held (rounding drift, a redelivered event), this
                    // makes the exchange clamp/reject the order instead of flipping the position to the
                    // opposite side. Confirmed via live testing: without it, exactly that happened.
                    // Closing side is always the opposite of how the trade was opened (trade.Side) - a Short
                    // (opened via Sell) closes via Buy, not evt's own side, which for a real order-fill exit
                    // matches anyway but for other paths isn't guaranteed to be set at all.
                    var exitSide = trade.Side == SharedOrderSide.Buy ? SharedOrderSide.Sell : SharedOrderSide.Buy;
                    var placeResult = await childClient.PlaceMarketOrderAsync(evt.BaseAsset, evt.QuoteAsset, exitSide, childQtyForTrade, clientOrderId, evt.Price, reduceOnly: true, orderPositionSide, ct);
                    if (!placeResult.Success)
                    {
                        // A reduce-only order can only ever be rejected for "nothing left to reduce" if the
                        // Child's real position is already flat - that can't happen while a real position
                        // remains open. Re-check ground truth before giving up: if it's genuinely gone (a
                        // race with something else that closed it - a redelivered/reconciliation-synthesized
                        // exit that got there first, or a manual action), mark this trade Closed instead of
                        // leaving it stuck as "Copied" forever. Without this, PositionReconciliationService
                        // re-synthesizes the same failing exit on every sweep indefinitely - confirmed live
                        // against Bybit testnet ("current position is zero, cannot fix reduce-only order qty"
                        // repeating every ~15s with the CopyTrade never actually closing).
                        var stillOpenOnChild = await IsChildPositionStillOpenAsync(childClient, evt.Symbol, evt.PositionSide, ct);
                        if (!stillOpenOnChild)
                        {
                            trade.Status = CopyTradeStatus.Closed;
                            trade.ClosedAt = DateTime.UtcNow;
                            trade.ClosedIndependentlyOfMaster = true;
                            await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Warning, CopyJournalEventType.Closed,
                                before: null, after: new { Reason = "AlreadyFlatOnChild", Message = placeResult.Error?.Message }, ct);
                            continue;
                        }

                        await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Error, CopyJournalEventType.Error, before: null, after: new { Reason = "ExitPlaceOrderFailed", Message = placeResult.Error?.Message }, ct);
                        continue; // don't block other open trades for this link
                    }
                    orderId = placeResult.Data!;
                }

                var exitPrice = await PollForFillAsync(childClient, evt.BaseAsset, evt.QuoteAsset, orderId, ct);

                // Sign-corrected for direction: trade.Side is the ENTRY side (Buy=Long, Sell=Short - same
                // convention exitSide above already relies on). A Short profits when price falls, so a plain
                // (exitPrice - entryPrice) without this flip previously came out inverted for every Short
                // close - a real bug (never surfaced because RealizedPnl was only ever journaled as JSON,
                // never asserted on by a test, until this became a user-facing aggregated dashboard number).
                var direction = trade.Side == SharedOrderSide.Buy ? 1m : -1m;
                decimal? realizedPnl = exitPrice != null && trade.ChildEntryPrice != null
                    ? (exitPrice.Value - trade.ChildEntryPrice.Value) * childQtyForTrade * direction
                    : null;

                // Overwritten on every close (partial or final), same "always reflects the latest close"
                // convention MasterTrade.ExitPrice/ExitOrderId already use - only when the fill is actually
                // confirmed, matching realizedPnl's own null-guard just above (an unconfirmed close shouldn't
                // clobber a previously-known price/order-id with a guess).
                if (exitPrice != null)
                {
                    trade.ChildExitPrice = exitPrice.Value;
                    trade.ChildExitOrderId = orderId;
                }

                if (isFullyClosingThisTrade)
                {
                    trade.Status = CopyTradeStatus.Closed;
                    trade.ClosedAt = DateTime.UtcNow;
                    trade.RealizedPnl = (trade.RealizedPnl ?? 0m) + (realizedPnl ?? 0m);
                    trade.LastRealizedAt = trade.ClosedAt;

                    await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Closed,
                        before: null, after: new { ExitPrice = exitPrice, RealizedPnl = realizedPnl }, ct);

                    // Only when there's an actual confirmed price/PnL to report - excludes paths like
                    // AlreadyFlatOnChild above (which also journals a Closed event, but with no fill data).
                    if (realizedPnl != null && trade.ChildEntryPrice != null)
                        await _positionCloseNotifier.NotifyAsync(group.UserId, evt.Symbol, evt.BaseAsset, realizedPnl.Value, trade.ChildEntryPrice.Value, childQtyForTrade, ct, group.TelegramTopicId);
                }
                else
                {
                    trade.MasterQty -= masterQtyForTrade;
                    trade.ChildQty -= childQtyForTrade;
                    trade.RealizedPnl = (trade.RealizedPnl ?? 0m) + (realizedPnl ?? 0m);
                    trade.LastRealizedAt = DateTime.UtcNow;

                    await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.PartiallyClosed,
                        before: null, after: new { ExitPrice = exitPrice, RealizedPnl = realizedPnl, ClosedQty = childQtyForTrade, RemainingMasterQty = trade.MasterQty, RemainingChildQty = trade.ChildQty }, ct);
                }
            }

            await _dbContext.SaveChangesAsync(ct);
        }

        /// <summary>
        /// Mirrors a Master TP/SL Set/Moved/Cancelled event (MasterOrderClassifier.ClassifyPositionDiff) onto
        /// the Child's own open Futures position via IChildTradingClient.SetPositionTpSlAsync/
        /// CancelPositionTpSlAsync (a position-level attribute on most exchanges, e.g. Bybit's Full-mode
        /// trading-stop — not a separate order). Not the same close-path as HandleExitFilledAsync: when a
        /// Master TP/SL actually triggers, that surfaces as a normal reduce-only Futures order fill, already
        /// classified as ExitFilled by MasterOrderClassifier.ClassifyFuturesOrder regardless of the
        /// StopOrderType Bybit attaches to it — this method never runs for that case, so there's no risk of
        /// the same close being double-handled here and in HandleExitFilledAsync.
        ///
        /// A Set/Moved price is translated from an absolute Master price into a percentage-of-entry offset,
        /// then re-applied to the Child's own (possibly slippage-different) entry price — replicating the
        /// Master's risk/reward ratio rather than a raw price that could be meaningless (or invalid) against
        /// a different entry. TpPrice/SlPrice persisted on CopyTrade are therefore always the Child-side
        /// price that should currently be active, which is exactly what PositionReconciliationService's TP/SL
        /// safety net (Soll) compares against the Child's live position (Ist).
        ///
        /// Out of scope (see doc/Feature Copytrading/Recon.txt, Prompt 2.3): Spot TP/SL is a different
        /// mechanism entirely (a separate trigger order, not a position attribute — see
        /// MasterOrderClassifier.ClassifySpotTriggerOrder) and isn't mirrored here. CopyLink.MaxSlPct's
        /// ongoing cap IS applied below (see the "MaxSlPct's ongoing half" comment further down) - ties into
        /// RuleEvaluator's entry-time half, see doc/Feature Copytrading/FEATURE_Copytrading_Userstories.md
        /// US-5/US-6. TrailingSlPct/CopyTradeSlMode.EngineManaged remain a distinct, not-yet-built feature
        /// (a continuously-running per-position price watcher, deliberately deferred - see IMPROVEMENTS.md);
        /// every CopyTrade this method touches otherwise stays in the default Native mode (verbatim Master
        /// mirroring, modulo the MaxSlPct cap).
        /// </summary>
        public async Task HandleTpSlEventAsync(int groupId, int linkId, MasterEvent evt, CancellationToken ct)
        {
            var link = await _dbContext.CopyLinks.Include(x => x.CopyGroup).SingleOrDefaultAsync(x => x.Id == linkId, ct);
            if (link == null || !link.Enabled)
                return;

            var group = link.CopyGroup;
            if (group.MasterTradingMode == TradingMode.Spot)
                return; // Spot TP/SL is a different mechanism, not mirrored here - see method doc comment.

            // Side-filtered: in Hedge mode Long and Short are independent positions each with their own
            // TP/SL - evt.PositionSide identifies which one this event belongs to (see MasterEvent.PositionSide's
            // doc comment); grabbing every Copied row for the symbol regardless of side would incorrectly
            // apply this TP/SL to the OTHER side's Child position too.
            var eventEntrySide = evt.PositionSide == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;
            var openTrades = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == link.Id && x.Symbol == evt.Symbol && x.Status == CopyTradeStatus.Copied && x.Side == eventEntrySide)
                .ToListAsync(ct);
            if (openTrades.Count == 0)
                return; // nothing open on this child for this symbol/side to attach a TP/SL to

            // Unlike exits, TP/SL is skipped in BOTH modes - even SoftStop's "let it wind down naturally"
            // posture means no more TP/SL changes are copied, only an eventual Close/PartialClose (this is
            // the fix for the reported bug: a "stop copying this coin" position kept getting the Master's
            // TP/SL changes mirrored, which SoftStop is specifically meant to prevent).
            var symbolStopMode = await GetSymbolStopModeAsync(link.Id, evt.Symbol, evt.PositionSide, ct);
            if (symbolStopMode != null)
            {
                await _copyJournal.LogAsync(group.UserId, group.Id, openTrades[0].Id, CopyJournalLevel.Info, CopyJournalEventType.TpSlSkippedSymbolStopped, before: null, after: new { evt.Symbol, evt.PositionSide, Mode = symbolStopMode.ToString() }, ct);
                return;
            }

            var childAccount = await _accountResolver.ResolveAsync(group.UserId, link.ChildAccountId, ct);
            if (childAccount == null)
            {
                _logger.LogError("CopyTradeExecutor: child account {AccountId} not found for link {LinkId}", link.ChildAccountId, link.Id);
                return;
            }

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode, applySymbolMapping: true);
            var cacheKey = $"{childAccount.Exchange}:{group.MasterTradingMode}";
            var orderPositionSide = await ResolveOrderPositionSideAsync(childClient, evt.BaseAsset, evt.QuoteAsset, evt.PositionSide, ct);
            var positionMode = orderPositionSide == null ? SharedPositionMode.OneWay : SharedPositionMode.HedgeMode;
            var isTakeProfit = evt.Type is MasterEventType.TpSet or MasterEventType.TpMoved or MasterEventType.TpCancelled;
            var isCancel = evt.Type is MasterEventType.TpCancelled or MasterEventType.SlCancelled;
            var side = isTakeProfit ? "TP" : "SL";

            // Multiple open CopyTrade rows for the same (link, symbol) only happen from aggregation-window
            // "followup buildout" entries (CopyEngineService's _lastEntryFilledAt) into the *same* underlying
            // exchange position - TP/SL is a single, per-position attribute there, not per buildout, so every
            // open row is kept in sync with the same values. The most recent row is the basis for the
            // percentage-of-entry translation below, closest in time to the position state "now".
            var referenceTrade = openTrades.OrderByDescending(x => x.CreatedAt).First();

            if (isCancel)
            {
                if ((isTakeProfit ? referenceTrade.TpPrice : referenceTrade.SlPrice) == null)
                    return; // already cleared (or never set) - nothing to do

                var cancelled = await childClient.CancelPositionTpSlAsync(evt.BaseAsset, evt.QuoteAsset, isTakeProfit, positionMode, evt.PositionSide, ct);
                if (!cancelled)
                {
                    _logger.LogWarning("CopyTradeExecutor: failed to cancel Child {Side} for link {LinkId} symbol {Symbol}", side, link.Id, evt.Symbol);
                    return;
                }

                foreach (var trade in openTrades)
                {
                    if (isTakeProfit) { trade.TpPrice = null; trade.ChildTpOrderId = null; }
                    else { trade.SlPrice = null; trade.ChildSlOrderId = null; }
                }

                await _copyJournal.LogAsync(group.UserId, group.Id, referenceTrade.Id, CopyJournalLevel.Info, CopyJournalEventType.TpSlSynced, before: null, after: new { Side = side, Action = "Cancelled" }, ct);
                await _dbContext.SaveChangesAsync(ct);
                return;
            }

            if (evt.MasterEntryPrice is null or 0m || referenceTrade.ChildEntryPrice == null)
            {
                // Can't translate a percentage offset without both entry prices (e.g. the Child's entry fill
                // price isn't confirmed yet) - skip for now. PositionReconciliationService's TP/SL check will
                // retry this once ChildEntryPrice is known, since the desired price would otherwise never get set.
                _logger.LogWarning("CopyTradeExecutor: cannot translate {Side} for link {LinkId} symbol {Symbol} - missing entry price(s)", side, link.Id, evt.Symbol);
                return;
            }

            var ratio = (evt.Price - evt.MasterEntryPrice.Value) / evt.MasterEntryPrice.Value;
            var childTriggerPrice = referenceTrade.ChildEntryPrice.Value * (1 + ratio);

            // MaxSlPct's ongoing half (the entry-time half lives in CheckAndApplyRuleEvaluationAsync): if the
            // Master moves its SL further away than the configured maximum, the Child's SL stays capped at
            // that maximum instead of following - per doc/Feature Copytrading/FEATURE_Copytrading_Userstories.md
            // US-6 point 2 ("bleibt der Child-SL beim erlaubten Maximum stehen"). Never widens a tighter SL -
            // see CopyRuleCalculator.CapSlPrice's own doc comment.
            var wasCapped = false;
            if (!isTakeProfit && link.MaxSlPct != null)
            {
                var cappedPrice = CopyRuleCalculator.CapSlPrice(referenceTrade.ChildEntryPrice.Value, childTriggerPrice, link.MaxSlPct.Value, evt.PositionSide);
                wasCapped = cappedPrice != childTriggerPrice;
                childTriggerPrice = cappedPrice;
            }

            // Same rounding need as ApplyDefaultTpSlFallbackAsync's identical call - the percentage-offset
            // translation above preserves decimal operand scale rather than the symbol's real price
            // precision, which some exchanges (confirmed: Bitget) reject outright. Rounded last, after any
            // MaxSlPct capping, so the cap math itself still operates on the true, unrounded value.
            childTriggerPrice = await _volumeCalculator.RoundPriceToSymbolStepAsync(childClient, cacheKey, evt.BaseAsset, evt.QuoteAsset, childTriggerPrice, ct);

            var setResult = await childClient.SetPositionTpSlAsync(evt.BaseAsset, evt.QuoteAsset, isTakeProfit, childTriggerPrice, positionMode, evt.PositionSide, ct);
            if (!setResult.Success)
            {
                _logger.LogWarning("CopyTradeExecutor: failed to set Child {Side} for link {LinkId} symbol {Symbol}: {Error}", side, link.Id, evt.Symbol, setResult.Error?.Message);
                await _copyJournal.LogAsync(group.UserId, group.Id, referenceTrade.Id, CopyJournalLevel.Warning, CopyJournalEventType.Error, before: null, after: new { Reason = "TpSlSetFailed", Side = side, Message = setResult.Error?.Message }, ct);
                return;
            }

            foreach (var trade in openTrades)
            {
                if (isTakeProfit) { trade.TpPrice = childTriggerPrice; trade.ChildTpOrderId = setResult.Data; }
                else { trade.SlPrice = childTriggerPrice; trade.ChildSlOrderId = setResult.Data; }
            }

            await _copyJournal.LogAsync(group.UserId, group.Id, referenceTrade.Id, CopyJournalLevel.Info, CopyJournalEventType.TpSlSynced,
                before: null, after: new { Side = side, MasterPrice = evt.Price, MasterEntryPrice = evt.MasterEntryPrice, ChildPrice = childTriggerPrice, ChildEntryPrice = referenceTrade.ChildEntryPrice, Capped = wasCapped }, ct);

            await _dbContext.SaveChangesAsync(ct);
        }

        /// <summary>
        /// Mirrors a still-open Master Limit entry order onto the Child as a pending Limit order (Prompt
        /// 2.4), before the Master's order ever fills — unlike HandleEntryFilledAsync, which only reacts
        /// after the fact. The CopyTrade row is created here already, with Status staying Pending and
        /// ChildEntryOrderId pointing at the mirrored order; HandleEntryFilledAsync's existing "reuse
        /// ChildEntryOrderId if already set" restart-idempotency branch is what later polls this same order
        /// for a fill once the Master's real EntryFilled event arrives (or escalates it — see that method).
        /// Futures only — Spot entries stay Market-on-fill, unchanged (a different, simpler existing path).
        /// The Limit price is copied 1:1 from the Master (an absolute entry price target, unlike TP/SL there
        /// is no "different entry to preserve a ratio against" to translate for).
        /// </summary>
        public async Task HandleEntryOrderPlacedAsync(int groupId, int linkId, MasterEvent evt, CancellationToken ct)
        {
            var link = await _dbContext.CopyLinks.Include(x => x.CopyGroup).SingleOrDefaultAsync(x => x.Id == linkId, ct);
            if (link == null || !link.Enabled)
                return;

            var group = link.CopyGroup;
            if (group.MasterTradingMode == TradingMode.Spot)
                return;

            var trade = await _dbContext.CopyTrades.SingleOrDefaultAsync(x => x.CopyLinkId == link.Id && x.MasterOrderId == evt.ExchangeOrderId, ct);
            if (trade != null && trade.ChildEntryOrderId != null)
                return; // already fully placed - redelivered event, no-op

            // Long opens via Buy, Short opens via Sell - see MasterEvent.PositionSide's doc comment.
            var entrySide = evt.PositionSide == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;

            if (trade == null)
            {
                var masterTradeId = await new MasterTradeTracker(_dbContext).FindOrCreateOpenMasterTradeIdAsync(
                    group.Id, evt.Symbol, evt.PositionSide, evt.BaseAsset, evt.QuoteAsset, evt.Qty, evt.Price, ct);

                trade = new CopyTrade
                {
                    CopyLinkId = link.Id,
                    MasterOrderId = evt.ExchangeOrderId,
                    MasterTradeId = masterTradeId,
                    Symbol = evt.Symbol,
                    BaseAsset = evt.BaseAsset,
                    QuoteAsset = evt.QuoteAsset,
                    Side = entrySide,
                    MasterQty = evt.Qty,
                    MasterEntryPrice = evt.Price,
                    Status = CopyTradeStatus.Pending,
                    CreatedAt = DateTime.UtcNow
                };
                _dbContext.CopyTrades.Add(trade);
                try
                {
                    await _dbContext.SaveChangesAsync(ct);
                }
                catch (DbUpdateException)
                {
                    await _copyJournal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { evt.ExchangeOrderId, Reason = "DuplicateEventRace" }, ct);
                    return;
                }
            }

            // Same block as HandleEntryFilledAsync's - a mirrored pending entry order is still a new/
            // enlarging entry in the making, so it's blocked identically in both SoftStop and Paused (fixes a
            // gap where a stopped/paused position could still get a fresh pending Child order placed for it).
            var symbolStopMode = await GetSymbolStopModeAsync(link.Id, evt.Symbol, evt.PositionSide, ct);
            if (symbolStopMode != null)
            {
                trade.Status = CopyTradeStatus.Rejected;
                trade.RejectReasonCode = "SymbolCopyingStopped";
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode }, ct);
                await _dbContext.SaveChangesAsync(ct);
                return;
            }

            if (link.RequiresManualSync)
            {
                // Only new/enlarging entries are blocked while this link is flagged out of sync -
                // HandleExitFilledAsync/HandleTpSlEventAsync never check this flag, so exits and TP/SL
                // safety events always keep running (explicit safety requirement: copying must never
                // itself create/enlarge a position at a stale, possibly-far-off entry point, but must
                // never block loss-avoidance/profit-taking either). See
                // PositionReconciliationService.ReconcileSyncStatusAsync for where this flag is set/cleared.
                //
                // Automatic mode gets one more chance before falling back to the same rejection: see
                // EvaluateAutomaticRecoveryAsync for the exact price-improvement rule. Manual mode (the
                // default) skips straight to rejecting, unchanged from before this branch existed.
                if (link.OutOfSyncRecoveryMode == CopyLinkRecoveryMode.Automatic && await EvaluateAutomaticRecoveryAsync(group, link, evt, ct))
                {
                    trade.Status = CopyTradeStatus.Rejected;
                    trade.RejectReasonCode = "AutoRecoverySynced";
                    // Recomputed rather than threaded through EvaluateAutomaticRecoveryAsync's return value -
                    // a pure function of link.RequiresManualSyncSince/now, a few milliseconds of drift between
                    // the gate's own check and this journal write doesn't matter for an audit-trail field.
                    var toleratedWorsePctUsed = ComputeConfiguredAutoRecoveryTolerancePct(link);
                    await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode, ToleratedWorsePctUsed = toleratedWorsePctUsed }, ct);
                    await _dbContext.SaveChangesAsync(ct);
                    return;
                }

                trade.Status = CopyTradeStatus.Rejected;
                trade.RejectReasonCode = link.OutOfSyncRecoveryMode == CopyLinkRecoveryMode.Automatic ? "AutoRecoveryWaitingForBetterPrice" : "ManualSyncRequired";
                // Info, not Warning - this fires again on every single Master entry attempt for as long as
                // the link stays out of sync, not just once. Still fully visible in the group's History view;
                // just no longer auto-forwarded to Telegram by CopyJournalTelegramDecorator, which used to
                // re-alert on every repeat (confirmed live as the actual spam source). The group-level
                // Green/Yellow/Red transition alert (PositionReconciliationService.UpdateTelegramSyncSeverityAsync)
                // now owns "out of sync" Telegram alerting, fired exactly once per real severity change.
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode }, ct);
                await _dbContext.SaveChangesAsync(ct);
                return;
            }

            if (await CheckAndApplyDailyLimitBrakeAsync(group, link, trade, ct))
                return;

            if (await CheckAndApplyRuleEvaluationAsync(group, link, trade, evt, ct))
                return;

            var childAccount = await _accountResolver.ResolveAsync(group.UserId, link.ChildAccountId, ct);
            if (childAccount == null)
            {
                _logger.LogError("CopyTradeExecutor: child account {AccountId} not found for link {LinkId}", link.ChildAccountId, link.Id);
                trade.Status = CopyTradeStatus.Error;
                trade.RejectReasonCode = "ChildAccountNotFound";
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Error, CopyJournalEventType.Error, before: null, after: new { trade.RejectReasonCode }, ct);
                await _dbContext.SaveChangesAsync(ct);
                return;
            }

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode, applySymbolMapping: true);
            var cacheKey = $"{childAccount.Exchange}:{group.MasterTradingMode}";
            var orderPositionSide = await ResolveOrderPositionSideAsync(childClient, evt.BaseAsset, evt.QuoteAsset, evt.PositionSide, ct);

            var volumeResult = await _volumeCalculator.CalculateAsync(childClient, cacheKey, evt.BaseAsset, evt.QuoteAsset, evt.Qty, link.Factor, evt.Price, ct);
            if (volumeResult.RejectCode != null)
            {
                trade.Status = CopyTradeStatus.Rejected;
                trade.RejectReasonCode = volumeResult.RejectCode.ToString();
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode }, ct);
                await _dbContext.SaveChangesAsync(ct);
                return;
            }

            var childQty = volumeResult.ChildQty!.Value;
            var clientOrderId = CopyOrderIds.Build(link.Id, CopyOrderTag.Entry, trade.Id);

            // Restart-idempotency, same pattern as HandleEntryFilledAsync: check whether this exact order was
            // already placed on the exchange (crash occurred after placement, before we durably recorded it).
            var openOrders = await childClient.GetOpenOrdersAsync(evt.BaseAsset, evt.QuoteAsset, ct);
            var existing = openOrders.FirstOrDefault(x => x.ClientOrderId == clientOrderId);

            string orderId;
            if (existing != null)
            {
                orderId = existing.OrderId;
            }
            else
            {
                await TryApplyMaxLeverageAsync(group, link, trade.Id, childClient, evt.Symbol, evt.BaseAsset, evt.QuoteAsset, evt.PositionSide, orderPositionSide, ct);
                var placeResult = await childClient.PlaceLimitOrderAsync(evt.BaseAsset, evt.QuoteAsset, entrySide, childQty, evt.Price, clientOrderId, orderPositionSide, ct);
                if (!placeResult.Success)
                {
                    trade.Status = CopyTradeStatus.Error;
                    trade.RejectReasonCode = placeResult.Error?.ErrorCode ?? "PlaceOrderFailed";
                    await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Error, CopyJournalEventType.Error, before: null, after: new { trade.RejectReasonCode, Message = placeResult.Error?.Message }, ct);
                    await _dbContext.SaveChangesAsync(ct);
                    return;
                }
                orderId = placeResult.Data!;
            }

            trade.ChildEntryOrderId = orderId;
            trade.ChildQty = childQty;
            // Status stays Pending — HandleEntryFilledAsync picks this row up (via the ChildEntryOrderId
            // reuse branch) once the Master's order actually fills.
            await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.EntryOrderSynced, before: null, after: new { Action = "Placed", trade.ChildQty, Price = evt.Price }, ct);
            await _dbContext.SaveChangesAsync(ct);
        }

        /// <summary>
        /// Cancel+replaces the Child's mirrored entry Limit order when the Master amends price/qty of their
        /// still-open order (Prompt 2.4). No amend/edit-order concept exists anywhere in
        /// CryptoExchange.Net.SharedApis (confirmed) — Bybit has a native amend endpoint but doesn't surface
        /// it through SharedApis, so for an exchange-agnostic implementation cancel+replace is the only path,
        /// not a fallback. Uses CopyOrderIds' revision parameter (EntryAmendCount) for the replacement's
        /// ClientOrderId — reusing the just-cancelled order's id risks the exchange (confirmed: Bybit)
        /// rejecting it as a duplicate, since cancelled ClientOrderIds are remembered too.
        /// </summary>
        public async Task HandleEntryOrderMovedAsync(int groupId, int linkId, MasterEvent evt, CancellationToken ct)
        {
            var link = await _dbContext.CopyLinks.Include(x => x.CopyGroup).SingleOrDefaultAsync(x => x.Id == linkId, ct);
            if (link == null || !link.Enabled)
                return;

            var group = link.CopyGroup;
            if (group.MasterTradingMode == TradingMode.Spot)
                return;

            var trade = await _dbContext.CopyTrades.SingleOrDefaultAsync(x => x.CopyLinkId == link.Id && x.MasterOrderId == evt.ExchangeOrderId && x.Status == CopyTradeStatus.Pending, ct);
            if (trade == null || trade.ChildEntryOrderId == null)
                return; // nothing mirrored yet to amend (link added late, or EntryOrderPlaced not processed yet) - no-op

            var childAccount = await _accountResolver.ResolveAsync(group.UserId, link.ChildAccountId, ct);
            if (childAccount == null)
            {
                _logger.LogError("CopyTradeExecutor: child account {AccountId} not found for link {LinkId}", link.ChildAccountId, link.Id);
                return;
            }

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode, applySymbolMapping: true);

            var cancelled = await childClient.CancelOrderAsync(evt.BaseAsset, evt.QuoteAsset, trade.ChildEntryOrderId, ct);
            if (!cancelled)
            {
                // Race: the Child's mirrored order may have already filled before the cancel reached the
                // exchange. If so, this is a completed entry, not an amendment target - leave it alone and
                // let the Master's eventual real EntryFilled event (or PositionReconciliationService) finalize
                // Status -> Copied, rather than risk placing a second entry.
                var currentOrder = await childClient.GetOrderAsync(evt.BaseAsset, evt.QuoteAsset, trade.ChildEntryOrderId, ct);
                if (currentOrder?.Status == SharedOrderStatus.Filled)
                {
                    _logger.LogInformation("CopyTradeExecutor: Child entry order for link {LinkId} symbol {Symbol} already filled before amend could cancel it - leaving as-is", link.Id, evt.Symbol);
                    return;
                }

                _logger.LogWarning("CopyTradeExecutor: failed to cancel Child entry order for link {LinkId} symbol {Symbol} while amending", link.Id, evt.Symbol);
                return;
            }

            var cacheKey = $"{childAccount.Exchange}:{group.MasterTradingMode}";
            var volumeResult = await _volumeCalculator.CalculateAsync(childClient, cacheKey, evt.BaseAsset, evt.QuoteAsset, evt.Qty, link.Factor, evt.Price, ct);
            if (volumeResult.RejectCode != null)
            {
                trade.Status = CopyTradeStatus.Rejected;
                trade.RejectReasonCode = volumeResult.RejectCode.ToString();
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode, Reason2 = "AmendmentVolumeRejected" }, ct);
                await _dbContext.SaveChangesAsync(ct);
                return;
            }

            // Durably record the amendment (new revision) before placing, so a crash between the cancel
            // above and a successful place resumes with the same deterministic ClientOrderId on restart.
            trade.EntryAmendCount++;
            await _dbContext.SaveChangesAsync(ct);

            var childQty = volumeResult.ChildQty!.Value;
            var clientOrderId = CopyOrderIds.Build(link.Id, CopyOrderTag.Entry, trade.Id, revision: trade.EntryAmendCount);

            var openOrders = await childClient.GetOpenOrdersAsync(evt.BaseAsset, evt.QuoteAsset, ct);
            var existing = openOrders.FirstOrDefault(x => x.ClientOrderId == clientOrderId);

            string orderId;
            if (existing != null)
            {
                orderId = existing.OrderId;
            }
            else
            {
                // Uses trade.Side (recorded when the mirrored order was first placed - HandleEntryOrderPlacedAsync),
                // not evt.PositionSide - an amendment can't change which side the Master's order is on.
                var tradePositionSide = trade.Side == SharedOrderSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long;
                var orderPositionSide = await ResolveOrderPositionSideAsync(childClient, evt.BaseAsset, evt.QuoteAsset, tradePositionSide, ct);
                var placeResult = await childClient.PlaceLimitOrderAsync(evt.BaseAsset, evt.QuoteAsset, trade.Side, childQty, evt.Price, clientOrderId, orderPositionSide, ct);
                if (!placeResult.Success)
                {
                    trade.Status = CopyTradeStatus.Error;
                    trade.RejectReasonCode = placeResult.Error?.ErrorCode ?? "PlaceOrderFailed";
                    await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Error, CopyJournalEventType.Error, before: null, after: new { trade.RejectReasonCode, Message = placeResult.Error?.Message }, ct);
                    await _dbContext.SaveChangesAsync(ct);
                    return;
                }
                orderId = placeResult.Data!;
            }

            trade.ChildEntryOrderId = orderId;
            trade.ChildQty = childQty;
            trade.MasterEntryPrice = evt.Price;
            await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.EntryOrderSynced, before: null, after: new { Action = "Moved", trade.ChildQty, Price = evt.Price }, ct);
            await _dbContext.SaveChangesAsync(ct);
        }

        /// <summary>Cancels the Child's mirrored entry Limit order when the Master cancels their still-open order before it filled (Prompt 2.4).</summary>
        public async Task HandleEntryOrderCancelledAsync(int groupId, int linkId, MasterEvent evt, CancellationToken ct)
        {
            var link = await _dbContext.CopyLinks.Include(x => x.CopyGroup).SingleOrDefaultAsync(x => x.Id == linkId, ct);
            if (link == null || !link.Enabled)
                return;

            var group = link.CopyGroup;
            if (group.MasterTradingMode == TradingMode.Spot)
                return;

            var trade = await _dbContext.CopyTrades.SingleOrDefaultAsync(x => x.CopyLinkId == link.Id && x.MasterOrderId == evt.ExchangeOrderId && x.Status == CopyTradeStatus.Pending, ct);
            if (trade == null || trade.ChildEntryOrderId == null)
                return; // nothing mirrored to cancel

            var childAccount = await _accountResolver.ResolveAsync(group.UserId, link.ChildAccountId, ct);
            if (childAccount == null)
            {
                _logger.LogError("CopyTradeExecutor: child account {AccountId} not found for link {LinkId}", link.ChildAccountId, link.Id);
                return;
            }

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode, applySymbolMapping: true);

            var cancelled = await childClient.CancelOrderAsync(evt.BaseAsset, evt.QuoteAsset, trade.ChildEntryOrderId, ct);
            if (!cancelled)
            {
                // Same race as HandleEntryOrderMovedAsync: already filled before our cancel reached the
                // exchange - leave it for the eventual EntryFilled/reconciliation to finalize as Copied.
                var currentOrder = await childClient.GetOrderAsync(evt.BaseAsset, evt.QuoteAsset, trade.ChildEntryOrderId, ct);
                if (currentOrder?.Status == SharedOrderStatus.Filled)
                {
                    _logger.LogInformation("CopyTradeExecutor: Child entry order for link {LinkId} symbol {Symbol} already filled before the Master's cancel reached it - leaving as-is", link.Id, evt.Symbol);
                    return;
                }

                _logger.LogWarning("CopyTradeExecutor: failed to cancel Child entry order for link {LinkId} symbol {Symbol}", link.Id, evt.Symbol);
                return;
            }

            trade.Status = CopyTradeStatus.Cancelled;
            await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.EntryOrderSynced, before: null, after: new { Action = "Cancelled" }, ct);
            await _dbContext.SaveChangesAsync(ct);
        }

        /// <summary>Daily-limit safety brake, shared by HandleEntryFilledAsync and HandleEntryOrderPlacedAsync — counts all CopyTrade rows for this link in the last 24h (including Rejected ones; a link generating lots of rejects still trips the brake). Returns true (this one entry Rejected, already saved) if the caller should stop.</summary>
        private async Task<bool> CheckAndApplyDailyLimitBrakeAsync(CopyGroup group, CopyLink link, CopyTrade trade, CancellationToken ct)
        {
            // This brake exists purely as a real-money safety net against a runaway link. A Simulator-Master
            // group can never touch real money (the Exchange Simulator's own hard safety guard refuses to run
            // against anything but a Demo/Testnet/Simulator Child) - and a compressed replay creates every
            // CopyTrade row within a few real minutes, all landing in the same real 24h bucket, so this check
            // would otherwise silently block any replay of more than ~50 historical trades partway through.
            var masterAccount = await _accountResolver.ResolveAsync(group.UserId, group.MasterAccountId, ct);
            if (masterAccount != null && string.Equals(masterAccount.Exchange, "Simulator", StringComparison.OrdinalIgnoreCase))
                return false;

            var since = DateTime.UtcNow.AddHours(-24);
            var count = await _dbContext.CopyTrades.CountAsync(x => x.CopyLinkId == link.Id && x.CreatedAt >= since, ct);
            var limit = _configuration.GetValue<int?>("Copytrading:DailyLinkTradeLimit") ?? 50;
            if (count <= limit)
                return false;

            trade.Status = CopyTradeStatus.Rejected;
            trade.RejectReasonCode = "DailyLimit";
            await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Warning, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode }, ct);

            // Deliberately does NOT pause the group anymore (see doc/Feature Copytrading/IMPROVEMENTS.md,
            // "DailyLinkTradeLimit safety brake silently paused the whole group" incident) - pausing stopped
            // MasterTrackerService's tracking session for the WHOLE group, which silently stopped mirroring
            // every subsequent Master event including real, profitable closes (HandleExitFilledAsync never
            // routes through this brake at all - exits/loss-avoidance always run, same posture as
            // CopyingStopped/RequiresManualSync elsewhere in this file). The safety purpose is still fully
            // preserved without pausing: this same check runs again on every future entry event and keeps
            // rejecting them for as long as the rolling 24h count (which counts Rejected rows too) stays over
            // the limit - a runaway link still can't place new/enlarging entries, it just no longer silently
            // takes every other link in the group, and every future exit for this link, down with it too.
            await _copyJournal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Warning, CopyJournalEventType.DailyLimitExceeded, before: null, after: new { LinkId = link.Id, count, limit }, ct);

            await _dbContext.SaveChangesAsync(ct);
            return true;
        }

        /// <summary>
        /// Evaluates this link's optional copy-rules (MinProfitRatePct/MinProfitAmount/MaxSlPct - see
        /// RuleEvaluator, doc/Feature Copytrading/FEATURE_Copytrading_Userstories.md US-5) against the
        /// Master's live TP/SL for this symbol/side at the moment of copying. A link with none of these
        /// configured always passes (today's unconditional-copy behavior, unchanged) without even resolving
        /// the Master account. Returns true (this one entry Rejected, already saved) if the caller should
        /// stop - same shape/calling convention as CheckAndApplyDailyLimitBrakeAsync, called right after it
        /// from both HandleEntryFilledAsync and HandleEntryOrderPlacedAsync. A Force-Copy override
        /// (ForceCopyRejectedTradeAsync) skips this method entirely rather than special-casing it here.
        /// </summary>
        private async Task<bool> CheckAndApplyRuleEvaluationAsync(CopyGroup group, CopyLink link, CopyTrade trade, MasterEvent evt, CancellationToken ct)
        {
            if (link.MinProfitRatePct == null && link.MinProfitAmount == null && link.MaxSlPct == null)
                return false;

            var masterAccount = await _accountResolver.ResolveAsync(group.UserId, group.MasterAccountId, ct);
            if (masterAccount == null)
                return false;

            var masterClient = _clientFactory.Create(masterAccount, group.MasterTradingMode);
            var masterPositions = await masterClient.GetPositionsAsync(ct);
            var masterPosition = masterPositions.FirstOrDefault(x => x.Symbol.Equals(evt.Symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == evt.PositionSide && x.PositionSize != 0);

            // approxChildQty: the pre-rounding Master*Factor estimate - VolumeCalculator's actual rounded
            // quantity isn't computed until later in PlaceEntryOrderAsync, and isn't needed for a threshold check.
            var ruleCode = RuleEvaluator.Evaluate(link, evt.PositionSide, evt.Price, masterPosition?.TakeProfitPrice, masterPosition?.StopLossPrice, evt.Qty * link.Factor);
            if (ruleCode == null)
                return false;

            trade.Status = CopyTradeStatus.Rejected;
            trade.RejectReasonCode = ruleCode.ToString();
            await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Rejected,
                before: null, after: new { trade.RejectReasonCode, MasterTp = masterPosition?.TakeProfitPrice, MasterSl = masterPosition?.StopLossPrice }, ct);
            await _dbContext.SaveChangesAsync(ct);
            return true;
        }

        /// <summary>
        /// Re-attempts a specific entry that was previously rejected by a copy-rule (RuleEvaluator/RuleCode -
        /// see doc/Feature Copytrading/FEATURE_Copytrading_Userstories.md US-5's "Force Copy" acceptance
        /// criterion), bypassing rule evaluation entirely - that's the whole point of the override. Only
        /// eligible for a rule-based rejection: DailyLimit/SymbolCopyingStopped/etc. have their own, separate
        /// resolution paths (the daily limit self-clears as the 24h window rolls forward; a symbol block is
        /// an explicit user pause) and aren't what US-5's Force-Copy was asking for. Reconstructs a minimal
        /// MasterEvent directly from the CopyTrade row's own already-persisted fields - the original event
        /// object was never itself persisted, but everything PlaceEntryOrderAsync needs already lives on the
        /// row (this is exactly why HandleEntryFilledAsync durably saves MasterQty/MasterEntryPrice/Symbol/
        /// BaseAsset/QuoteAsset/Side onto the trade before ever evaluating anything that could reject it).
        /// </summary>
        public async Task<(bool Success, ApiError? Error)> ForceCopyRejectedTradeAsync(int copyTradeId, CancellationToken ct)
        {
            var trade = await _dbContext.CopyTrades.Include(x => x.CopyLink).ThenInclude(x => x.CopyGroup).SingleOrDefaultAsync(x => x.Id == copyTradeId, ct);
            if (trade == null)
                return (false, ApiErrors.CopyTradeNotFound);

            if (trade.Status != CopyTradeStatus.Rejected || !Enum.TryParse<RuleCode>(trade.RejectReasonCode, out _))
                return (false, ApiErrors.CopyTradeNotForceCopyable);

            var link = trade.CopyLink;
            var group = link.CopyGroup;
            var evt = new MasterEvent
            {
                GroupId = group.Id,
                MasterAccountId = group.MasterAccountId,
                Symbol = trade.Symbol,
                BaseAsset = trade.BaseAsset,
                QuoteAsset = trade.QuoteAsset,
                Type = MasterEventType.EntryFilled,
                Qty = trade.MasterQty,
                Price = trade.MasterEntryPrice,
                PositionSide = trade.Side == SharedOrderSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long,
                ExchangeOrderId = trade.MasterOrderId,
                Timestamp = DateTime.UtcNow
            };

            trade.Status = CopyTradeStatus.Pending;
            await _dbContext.SaveChangesAsync(ct);

            await PlaceEntryOrderAsync(group, link, trade, evt, trade.Side, isFollowupBuildout: false, ct);
            return trade.Status == CopyTradeStatus.Copied ? (true, null) : (false, ApiErrors.OrderPlacementFailed(trade.RejectReasonCode ?? "ForceCopyFailed"));
        }

        /// <summary>
        /// Only called when link.OutOfSyncRecoveryMode == Automatic and the link is currently flagged
        /// RequiresManualSync - decides whether THIS entry event's price makes it worth catching the Child
        /// fully up to Master*Factor right now, instead of continuing to wait for a better opportunity (see
        /// CopyLinkRecoveryMode's doc comment for the exact rule):
        ///   - Child currently flat for this symbol/side: favorable if this fill's price is better than the
        ///     Master's own current average entry price (Long: lower, Short: higher).
        ///   - Child already holds a (too-small) position: favorable only if enlarging it to the full target
        ///     size at this fill's price would improve the CHILD's own resulting blended average - never
        ///     enlarges into a worse average, per explicit requirement.
        /// Does its own small live-position fetch (Master + Child) rather than threading this through
        /// SyncChildToMasterAsync itself, to avoid touching that already-hardened, heavily-tested method's
        /// internals - if favorable, delegates the actual catch-up to it unchanged.
        /// Returns true if a catch-up sync was attempted (SyncChildToMasterAsync logs/handles its own
        /// outcome independently, including a failure), false if conditions weren't favorable and the
        /// caller should keep waiting (reject exactly as Manual mode does today).
        /// </summary>
        private async Task<bool> EvaluateAutomaticRecoveryAsync(CopyGroup group, CopyLink link, MasterEvent evt, CancellationToken ct)
        {
            var masterAccount = await _accountResolver.ResolveAsync(group.UserId, group.MasterAccountId, ct);
            if (masterAccount == null)
                return false;

            var masterClient = _clientFactory.Create(masterAccount, group.MasterTradingMode);
            var masterPositions = await masterClient.GetPositionsAsync(ct);
            var masterPosition = masterPositions.FirstOrDefault(x => x.Symbol.Equals(evt.Symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == evt.PositionSide && x.PositionSize != 0);
            // Master already flat again (closed between the event firing and this check), or no usable
            // average price to compare against - nothing to evaluate, keep waiting.
            if (masterPosition == null || masterPosition.AverageOpenPrice is not > 0)
                return false;

            var childAccount = await _accountResolver.ResolveAsync(group.UserId, link.ChildAccountId, ct);
            if (childAccount == null)
                return false;

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode, applySymbolMapping: true);
            var childPositions = await childClient.GetPositionsAsync(ct);
            var childPosition = childPositions.FirstOrDefault(x => x.Symbol.Equals(evt.Symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == evt.PositionSide && x.PositionSize != 0);

            var tolerancePct = ComputeConfiguredAutoRecoveryTolerancePct(link);
            if (!CopySyncCalculator.IsAutomaticRecoveryFavorable(evt.Price, masterPosition.PositionSize, link.Factor, masterPosition.AverageOpenPrice, childPosition, evt.PositionSide, tolerancePct))
                return false;

            await SyncChildToMasterAsync(group.Id, link.Id, evt.Symbol, evt.PositionSide, isAutomatic: true, ct);
            return true;
        }

        /// <summary>CopySyncCalculator.ComputeAutoRecoveryTolerancePct bound to this link's own
        /// RequiresManualSyncSince and the Copytrading:AutoRecoveryMaxTolerancePct/AutoRecoveryToleranceRampHours
        /// config - shared between EvaluateAutomaticRecoveryAsync's own gate and the two call sites that log
        /// it into the AutoRecoverySynced journal entry for auditability (see that entry's own comment).</summary>
        private decimal ComputeConfiguredAutoRecoveryTolerancePct(CopyLink link)
            => CopySyncCalculator.ComputeAutoRecoveryTolerancePct(
                link.RequiresManualSyncSince, DateTime.UtcNow,
                _configuration.GetValue<decimal?>("Copytrading:AutoRecoveryMaxTolerancePct") ?? 2.0m,
                TimeSpan.FromHours(_configuration.GetValue<double?>("Copytrading:AutoRecoveryToleranceRampHours") ?? 24.0));

        /// <summary>
        /// Brings the Child's live position for (link, symbol, side) to Master*Factor via a real delta order
        /// - shared by CopyController.SyncPositionAsync (the dashboard's manual "Copy" button) and
        /// PositionReconciliationService (automatic correction on sweeps after the first one since startup -
        /// see that class's doc comment for why the first sweep is observe-only). Never trades on the
        /// Master account - if Master has no position for this symbol/side, "syncing" would really just be a
        /// Close under a confusing label, so this refuses (MasterHasNoPosition) rather than guessing.
        ///
        /// positionSide identifies WHICH of the Master's positions for this symbol to sync - in Hedge mode
        /// (confirmed live: both Master- and Child-side accounts can run Hedge mode, where Long and Short are
        /// independent, simultaneous positions - see IMPROVEMENTS.md) a symbol can have two, and callers
        /// (PositionReconciliationService, CopyController) invoke this once per (symbol, side) pair actually
        /// found on the Master. The Master lookup below always filters strictly by this side (the caller
        /// already discovered it from Master's own live data, Hedge or OneWay makes no difference there). The
        /// Child lookup is mode-aware: a Hedge-mode Child also has independent Long/Short slots, so it's
        /// filtered strictly by side too (the OTHER side's Child position, if any, is unrelated and must not
        /// be touched); a OneWay-mode Child has only one slot for the whole symbol regardless of side, so any
        /// position found there is presumed to belong to it - matched without a side filter, which is what
        /// lets the signed-quantity comparison below self-heal a Child that's on the wrong side entirely
        /// (only possible under OneWay, since Hedge can't misfile a position under the wrong slot).
        /// </summary>
        public async Task<(SyncOutcome Outcome, ApiError? Error)> SyncChildToMasterAsync(int groupId, int linkId, string symbol, SharedPositionSide positionSide, bool isAutomatic, CancellationToken ct, decimal? slippageTolerancePct = null)
        {
            var link = await _dbContext.CopyLinks.Include(x => x.CopyGroup).SingleOrDefaultAsync(x => x.Id == linkId, ct);
            if (link == null || !link.Enabled)
                return (SyncOutcome.MasterHasNoPosition, ApiErrors.CopyLinkNotFound);

            var group = link.CopyGroup;
            var masterAccount = await _accountResolver.ResolveAsync(group.UserId, group.MasterAccountId, ct);
            var childAccount = await _accountResolver.ResolveAsync(group.UserId, link.ChildAccountId, ct);
            if (masterAccount == null || childAccount == null)
                return (SyncOutcome.MasterHasNoPosition, ApiErrors.NoApiKeyConfigured);

            var masterClient = _clientFactory.Create(masterAccount, group.MasterTradingMode);
            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode, applySymbolMapping: true);

            var masterPositions = await masterClient.GetPositionsAsync(ct);
            var masterPosition = masterPositions
                .FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide && x.PositionSize != 0);
            if (masterPosition == null)
                return (SyncOutcome.MasterHasNoPosition, ApiErrors.CannotSyncWithoutMasterPosition);

            var (baseAsset, quoteAsset) = CopySyncCalculator.SplitUsdtQuotedSymbol(masterPosition);
            var childPositions = await childClient.GetPositionsAsync(ct);
            var childMode = await childClient.GetPositionModeAsync(baseAsset, quoteAsset, ct);
            // A manual sync is explicitly user-triggered and comparatively rare, so the extra REST call is
            // acceptable here - unlike the automated entry path (HandleEntryFilledAsync), which only
            // attempts this narrower, opposite-side-only check to avoid adding latency to every single
            // trade. Bybit rejects the switch outright if the symbol already has any open position or
            // order (see TrySetHedgeModeAsync's doc comment) - expected and harmless, the OneWay handling
            // below still applies whenever that happens.
            if (childMode == SharedPositionMode.OneWay && await childClient.TrySetHedgeModeAsync(baseAsset, quoteAsset, ct))
                childMode = SharedPositionMode.HedgeMode;
            // OneWay: only one slot for the whole symbol - match on symbol alone so a Child wrongly sitting
            // on the opposite side is still found (and then corrected via the signed comparison below).
            // Hedge: Long/Short are independent slots - matching the OTHER side's position here would
            // incorrectly treat an unrelated, legitimately-open position as this side's current state.
            var childPosition = childMode == SharedPositionMode.HedgeMode
                ? childPositions.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide && x.PositionSize != 0)
                : childPositions.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSize != 0);

            // The OneWay self-heal above (matching on symbol alone) assumes any position sitting in that
            // single slot is a Child mistake on the wrong side - true only when the Master itself holds
            // just one side. If the Master legitimately holds BOTH sides independently (Hedge-style) for
            // this symbol, the Child's single OneWay slot can never mirror both; placing a plain
            // (non-positionSide) order here would net against/close the existing opposite-side Child
            // position instead of opening an independent one - confirmed live: syncing a Master NEAR Long
            // replaced an existing, unrelated Child NEAR Short. Refuse instead of silently destroying that
            // position - the Child must be switched to Hedge mode for this symbol first.
            if (childMode == SharedPositionMode.OneWay && childPosition != null && childPosition.PositionSide != positionSide)
            {
                var oppositeSide = childPosition.PositionSide;
                var masterHoldsOppositeSideToo = masterPositions.Any(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == oppositeSide && x.PositionSize != 0);
                if (masterHoldsOppositeSideToo)
                {
                    await _copyJournal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Error, CopyJournalEventType.Error,
                        before: null, after: new { Action = isAutomatic ? "AutoSync" : "ManualSync", Symbol = symbol, LinkId = link.Id, PositionSide = positionSide, Reason = "ChildAccountNotInHedgeMode", ExistingChildSide = oppositeSide }, ct);
                    return (SyncOutcome.OrderFailed, ApiErrors.OrderPlacementFailed($"Child account is in One-Way mode for {symbol} and already holds a {oppositeSide} position, but Master holds independent Long and Short positions on this symbol. Switch the Child account to Hedge mode for {symbol} before syncing - otherwise this order would close/replace the existing {oppositeSide} position instead of opening an independent one."));
                }
            }

            // Signed (positive = Long, negative = Short) so a single comparison/delta catches both magnitude
            // drift and (OneWay Child only - see above) the Child sitting on the wrong side entirely - see
            // CopySyncCalculator.SignedQty.
            var masterQty = masterPosition.PositionSize;
            var childQty = childPosition?.PositionSize ?? 0m;
            var signedMasterQty = CopySyncCalculator.SignedQty(masterQty, masterPosition.PositionSide);
            var signedChildQty = childPosition == null ? 0m : CopySyncCalculator.SignedQty(childQty, childPosition.PositionSide);
            if (CopySyncCalculator.IsInSync(signedMasterQty, link.Factor, signedChildQty))
                return (SyncOutcome.AlreadyInSync, null);

            // Same convention as every other VolumeCalculator cache key in this class (childAccount.Exchange:
            // TradingMode) - this call site previously used a differently-shaped key (account ids instead of
            // exchange name), which meant it could never hit the cache any other code path had already
            // warmed and instead did its own fresh, uncached GetAllSymbolRulesAsync REST call on every single
            // manual sync. Confirmed live: under load (many concurrent requests against the same Bitget
            // account), that redundant fetch failed transiently, and RoundToSymbolStepAsync's documented
            // "shouldn't normally happen" null-match fallback silently sent the raw, unrounded quantity (e.g.
            // 14.4 XRP where Bitget requires whole-number contracts) to PlaceMarketOrderAsync - rejected
            // outright ("40017 Parameter verification failed size"), leaving the manual sync a silent no-op.
            var cacheKey = $"{childAccount.Exchange}:{group.MasterTradingMode}";
            // Rounded as a magnitude (RoundToSymbolStepAsync/ExchangeHelpers.ApplyRules isn't guaranteed
            // correct for a negative input) - masterQty*factor is always >= 0, sign is reapplied after.
            var desiredChildQty = await _volumeCalculator.RoundToSymbolStepAsync(childClient, cacheKey, baseAsset, quoteAsset, masterQty * link.Factor, ct);
            var desiredSignedChildQty = CopySyncCalculator.SignedQty(desiredChildQty, masterPosition.PositionSide);
            var delta = desiredSignedChildQty - signedChildQty;
            var entrySide = masterPosition.PositionSide == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy;
            var orderPositionSide = childMode == SharedPositionMode.HedgeMode ? positionSide : (SharedPositionSide?)null;

            decimal? confirmedFillPrice = null;
            ApiError? chunkFailureError = null;
            var filledQty = 0m;
            // Hoisted out of the `if (delta != 0m)` block below (default false, matching "no order placed")
            // so ChildEntryPrice computation after the block can see whether the order that just ran was a
            // pure reduction or not - needed to know whether the average price should even change.
            var reduceOnly = false;
            if (delta != 0m)
            {
                var side = delta > 0 ? SharedOrderSide.Buy : SharedOrderSide.Sell;
                // Only safe to mark reduceOnly when this order purely shrinks the Child's existing position
                // toward zero without crossing it - otherwise (opening from flat, enlarging further in the
                // same direction, or flipping straight through zero to the opposite side, e.g. a Child
                // wrongly sitting Long while the Master is Short - exactly the bug this signed comparison
                // exists to self-heal) reduceOnly would get the order clamped/rejected instead of correcting
                // the position, so it must be a normal (non-reduce-only) order in those cases.
                reduceOnly = signedChildQty != 0m && Math.Sign(delta) == -Math.Sign(signedChildQty) && Math.Abs(delta) <= Math.Abs(signedChildQty);

                // Same MaxLeverage handling as a fresh entry-fill copy (HandleEntryFilledAsync/
                // HandleEntryOrderPlacedAsync via TryApplyMaxLeverageAsync) - previously missing here
                // entirely, confirmed live: a link stuck in a recurring AutoRecoveryWaitingForBetterPrice/
                // AutoRecoverySynced loop (this method is what actually places the top-up order) never once
                // applied its configured MaxLeverage, silently staying at whatever leverage the Child account
                // already had. Only for orders that open/enlarge the position - a pure reduction has nothing
                // to open at a new leverage, and best-effort like every other call site (failure is journaled
                // but never blocks the sync itself). No CopyTradeId yet - this method's own trade row is only
                // resolved well after the order is placed (see below) - same null-CopyTradeId convention
                // already used by this method's other pre-order-placement journal entries.
                if (!reduceOnly)
                    await TryApplyMaxLeverageAsync(group, link, null, childClient, symbol, baseAsset, quoteAsset, positionSide, orderPositionSide, ct);

                // A manually-synced Master position can have been open for days/weeks - AverageOpenPrice is
                // its cost basis, not a current market price, and exchanges that need a reference price to
                // simulate a Market order (confirmed: Bybit) use it as a price-band anchor, not a limit price
                // to fill at. A stale cost basis there gets the order rejected outright (confirmed live:
                // LINKUSDT "order price higher than the maximum buying price") or, worse, silently accepted
                // as a resting order that never fills (confirmed live: NEARUSDT). Prefer an actually-fresh
                // ticker price; only fall back to the stale cost basis if the ticker call itself fails.
                var referencePrice = await childClient.GetLastPriceAsync(baseAsset, quoteAsset, ct) ?? masterPosition.AverageOpenPrice;

                // A large Master position combined with a large Factor can need a delta bigger than the
                // exchange allows in one Market order (confirmed live: 13,005 MASK - Master position * a 5x
                // Factor - rejected outright, "exceeds maximum limit allowed", Bybit error 10001, since a
                // single Market order on that symbol is capped well below that). Split into several
                // sequential orders instead of failing the whole sync when that happens; a single normal
                // sync (the overwhelmingly common case) still places exactly one order, unchanged.
                var maxOrderQty = await childClient.GetMaxMarketOrderQuantityAsync(baseAsset, quoteAsset, ct);
                var absDelta = Math.Abs(delta);
                List<decimal> chunkQuantities;
                if (maxOrderQty is > 0m && absDelta > maxOrderQty.Value)
                {
                    var chunkCount = (int)Math.Ceiling(absDelta / maxOrderQty.Value);
                    var baseChunkQty = await _volumeCalculator.RoundToSymbolStepAsync(childClient, cacheKey, baseAsset, quoteAsset, absDelta / chunkCount, ct);
                    chunkQuantities = baseChunkQty > 0m
                        ? Enumerable.Repeat(baseChunkQty, chunkCount - 1).Append(absDelta - baseChunkQty * (chunkCount - 1)).ToList()
                        : [absDelta]; // pathological rounding fallback - shouldn't happen in practice, falls back to a single (still oversized, will be rejected) order rather than looping forever
                }
                else
                {
                    chunkQuantities = [absDelta];
                }

                var filledNotional = 0m;
                for (var i = 0; i < chunkQuantities.Count; i++)
                {
                    var chunkQty = chunkQuantities[i];
                    var chunkLabel = chunkQuantities.Count > 1 ? $" (chunk {i + 1}/{chunkQuantities.Count})" : "";
                    var clientOrderId = CopyOrderIds.BuildManual(link.Id, CopyOrderTag.ManualSync);
                    var result = await childClient.PlaceMarketOrderAsync(baseAsset, quoteAsset, side, chunkQty, clientOrderId, referencePrice, reduceOnly: reduceOnly, orderPositionSide, ct, slippageTolerancePct);
                    if (!result.Success)
                    {
                        // SlippageTolerancePct/ReferencePrice added after a live case where a manual sync
                        // still failed with the same 30208/30209 price-band rejection even after the "retry
                        // with larger tolerance" dialog - without these, there was no way to confirm from the
                        // journal alone whether the retry actually used the higher tolerance, or what
                        // reference price the rejected order was even evaluated against.
                        await _copyJournal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Error, CopyJournalEventType.Error,
                            before: null, after: new { Action = isAutomatic ? "AutoSync" : "ManualSync", Symbol = symbol, LinkId = link.Id, ClientOrderId = clientOrderId, Side = side, Qty = chunkQty, ChunkIndex = i + 1, ChunkCount = chunkQuantities.Count, ReduceOnly = reduceOnly, ReferencePrice = referencePrice, SlippageTolerancePct = slippageTolerancePct ?? 5m, ErrorCode = result.Error?.ErrorCode, Message = result.Error?.Message }, ct);
                        // The raw exchange error code is embedded in the message text (not just the
                        // ApiError's own Code, which is this app's internal catalog id, e.g. "-10020") so the
                        // UI can reliably detect a Bybit 30208/30209 price-band rejection specifically and
                        // offer a "retry with a larger tolerance" prompt instead of just showing a generic
                        // failure.
                        chunkFailureError = ApiErrors.OrderPlacementFailed($"[{result.Error?.ErrorCode}] {result.Error?.Message}{chunkLabel}");
                        break;
                    }

                    // A successful *submission* (result.Success) is not the same as a successful *fill*.
                    // PlaceMarketOrderAsync passes masterPosition.AverageOpenPrice as a reference price -
                    // needed by exchanges (confirmed: Bybit) that don't have a true unconditional Market
                    // order and instead simulate one via an aggressively-priced Limit order using that
                    // reference price. For a position that's been open a while, AverageOpenPrice is a cost
                    // basis, not a current market price - if the market has since moved away from it, Bybit
                    // either rejects the order outright (confirmed live: "30208/30209 order price higher/
                    // lower than max/min buying/selling price") or - the more dangerous case, confirmed live
                    // via Trade/group 4 link 5 NEARUSDT Short - silently ACCEPTS it as a resting Limit order
                    // that never actually fills, while this method would otherwise happily mark the sync as
                    // successful and write the (never-actually-reached) desired quantity into the DB. Reusing
                    // the same fill-confirmation poll HandleEntryFilledAsync already uses for exactly this
                    // reason.
                    var chunkFillPrice = await PollForFillAsync(childClient, baseAsset, quoteAsset, result.Data!, ct);
                    if (chunkFillPrice == null)
                    {
                        // Best-effort cleanup - don't leave a stray, unfilled order resting on the exchange book.
                        await childClient.CancelOrderAsync(baseAsset, quoteAsset, result.Data!, ct);
                        await _copyJournal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Error, CopyJournalEventType.Error,
                            before: null, after: new { Action = isAutomatic ? "AutoSync" : "ManualSync", Symbol = symbol, LinkId = link.Id, ClientOrderId = clientOrderId, Side = side, Qty = chunkQty, ChunkIndex = i + 1, ChunkCount = chunkQuantities.Count, ReduceOnly = reduceOnly, Reason = "OrderNotFilled" }, ct);
                        chunkFailureError = ApiErrors.OrderPlacementFailed($"Order was accepted but did not fill in time and was cancelled{chunkLabel} - the reference price may have been too far from the current market.");
                        break;
                    }

                    filledQty += chunkQty;
                    filledNotional += chunkQty * chunkFillPrice.Value;
                }

                confirmedFillPrice = filledQty > 0m ? filledNotional / filledQty : null;
            }

            // The Child's new average entry price for this position - previously this method only ever
            // updated MasterQty/ChildQty when enlarging/reducing an already-tracked position, leaving
            // ChildEntryPrice permanently stale/null even after a real fill changed it (confirmed live:
            // SUSHIUSDT's Short average was never recorded across two real syncs, so a later "was this sync
            // actually favorable" check had nothing in the DB to compare against). Three cases:
            // - A pure reduction never changes the average of what remains - backfilled from the live
            //   exchange snapshot only because this method has never recorded it before, not because a
            //   reduction itself would change it.
            // - Opening from flat, or flipping straight through zero to the opposite side: the entire
            //   resulting position was acquired at this order's own (chunk-blended) fill price.
            // - Enlarging in the same direction: blend the LIVE pre-order Child position (not this trade's
            //   own possibly-stale/never-set ChildEntryPrice - childPosition is a fresh REST read from
            //   earlier in this same call) with this order's fill price, weighted by size.
            decimal? newChildEntryPrice;
            if (reduceOnly)
            {
                newChildEntryPrice = childPosition?.AverageOpenPrice;
            }
            else if (signedChildQty == 0m || Math.Sign(signedChildQty) != Math.Sign(desiredSignedChildQty))
            {
                newChildEntryPrice = confirmedFillPrice;
            }
            else if (confirmedFillPrice != null && childPosition?.AverageOpenPrice != null && (childQty + filledQty) > 0m)
            {
                newChildEntryPrice = (childQty * childPosition.AverageOpenPrice.Value + filledQty * confirmedFillPrice.Value) / (childQty + filledQty);
            }
            else
            {
                newChildEntryPrice = confirmedFillPrice ?? childPosition?.AverageOpenPrice;
            }

            // Reflects only what actually filled - may be less than the full desiredChildQty if a later
            // chunk failed partway through a split sync (see above). Never assume the full target was
            // reached just because some chunks succeeded; the DB must match the real exchange state, not the
            // original intent, exactly like PollForFillAsync's fill-confirmation exists to guarantee for a
            // single order.
            var actualNewSignedChildQty = signedChildQty + (delta > 0 ? 1 : -1) * filledQty;
            var actualNewChildQty = Math.Abs(actualNewSignedChildQty);

            link.RequiresManualSync = chunkFailureError != null;

            // Keep the normal DB bookkeeping in sync with what just happened on the exchange - without this,
            // a synced position would stay invisible to TP/SL reconciliation and the event-driven exit path
            // (both key off CopyTrade rows), so a later Master close would never correctly close this Child
            // position again. Uses the just-computed actualNewChildQty rather than re-reading the Child's
            // position immediately after the order - exchange position endpoints can lag a fill by a poll
            // cycle or more (confirmed live for Bybit's TP/SL propagation elsewhere in this codebase), so a
            // re-read here risks seeing stale "still 0" data and silently skipping the bookkeeping. Runs
            // regardless of chunkFailureError - a partial fill is still a real change to the Child's
            // position and must be recorded, not just the fully-successful case.
            // OrderByDescending+FirstOrDefault, not SingleOrDefault: this business invariant (at most one
            // Copied row per link/symbol/side) can be violated in practice - confirmed live, more than one
            // "Copied" row existed for the same link/symbol/side after a burst of concurrent reconciliation
            // activity. SingleOrDefaultAsync would throw and permanently break every future sync for that
            // symbol until someone fixed the data by hand; picking the most recent row instead keeps this
            // self-healing (the older row(s) are stale duplicates, not meaningfully different trades).
            var trade = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == link.Id && x.Symbol == symbol && x.Status == CopyTradeStatus.Copied && x.Side == entrySide)
                .OrderByDescending(x => x.Id)
                .FirstOrDefaultAsync(ct);
            // Captured before trade.ChildEntryPrice is possibly overwritten below - the journal entry logs
            // both the before and after price so a sync's actual price impact is visible after the fact,
            // not just the desired/actual quantities.
            var previousChildEntryPrice = trade?.ChildEntryPrice ?? childPosition?.AverageOpenPrice;
            if (actualNewChildQty <= 0m)
            {
                if (trade != null)
                {
                    trade.Status = CopyTradeStatus.Closed;
                    trade.ClosedAt = DateTime.UtcNow;
                }
            }
            else if (trade == null)
            {
                var masterTradeId = await new MasterTradeTracker(_dbContext).FindOrCreateOpenMasterTradeIdAsync(
                    group.Id, symbol, positionSide, baseAsset, quoteAsset, masterQty, masterPosition.AverageOpenPrice ?? 0m, ct);

                _dbContext.CopyTrades.Add(new CopyTrade
                {
                    CopyLinkId = link.Id,
                    MasterOrderId = CopyOrderIds.BuildManual(link.Id, CopyOrderTag.ManualSync),
                    MasterTradeId = masterTradeId,
                    Symbol = symbol,
                    BaseAsset = baseAsset,
                    QuoteAsset = quoteAsset,
                    Side = entrySide,
                    MasterQty = masterQty,
                    MasterEntryPrice = masterPosition.AverageOpenPrice ?? 0m,
                    ChildQty = actualNewChildQty,
                    ChildEntryPrice = newChildEntryPrice ?? masterPosition.AverageOpenPrice,
                    Status = CopyTradeStatus.Copied,
                    CreatedAt = DateTime.UtcNow
                });
            }
            else
            {
                // Also re-corrects trade.Side if it was ever recorded wrong (e.g. a Short bootstrapped/synced
                // before this side-awareness existed) - self-healing, same reasoning as the signed-quantity
                // comparison above.
                trade.Side = entrySide;
                trade.MasterQty = masterQty;
                trade.ChildQty = actualNewChildQty;
                // Falls back to whatever was already recorded rather than clobbering it with null, in the
                // rare case newChildEntryPrice couldn't be determined at all (e.g. the live Child position
                // read failed to report an AverageOpenPrice).
                trade.ChildEntryPrice = newChildEntryPrice ?? trade.ChildEntryPrice;
            }

            await _dbContext.SaveChangesAsync(ct);

            await _copyJournal.LogAsync(group.UserId, group.Id, trade?.Id, CopyJournalLevel.Info, CopyJournalEventType.ManualSync,
                before: new { MasterQty = masterQty, ChildQty = childQty, ChildEntryPrice = previousChildEntryPrice },
                after: new { MasterQty = masterQty, DesiredChildQty = desiredChildQty, ActualNewChildQty = actualNewChildQty, ChildEntryPrice = trade?.ChildEntryPrice ?? newChildEntryPrice, PositionSide = masterPosition.PositionSide, LinkId = link.Id, Trigger = isAutomatic ? "Reconciliation" : "Manual" }, ct);

            if (chunkFailureError != null)
                return (SyncOutcome.OrderFailed, chunkFailureError);

            return (SyncOutcome.Synced, null);
        }

        /// <summary>Ground-truth check used when a reduce-only close order gets rejected - see the call site in HandleExitFilledAsync. Fails safe (returns true, "still open") on any error, so a transient REST failure never causes a false-positive Close. Side-specific - a Hedge account's OTHER side for this symbol being open doesn't mean THIS side still is.</summary>
        private static async Task<bool> IsChildPositionStillOpenAsync(IChildTradingClient client, string symbol, SharedPositionSide positionSide, CancellationToken ct)
        {
            try
            {
                var positions = await client.GetPositionsAsync(ct);
                return positions.Any(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.PositionSide == positionSide && x.PositionSize != 0);
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// Resolves the PositionSide to pass on an order/TP-SL request: null for a OneWay account/symbol
        /// (the exchange infers everything from side/reduceOnly alone), or the given side itself for a Hedge
        /// one (Long and Short are independent, simultaneous positions there and the exchange needs to be
        /// told which one this applies to) - see IChildTradingClient.GetPositionModeAsync/PlaceMarketOrderAsync's
        /// doc comments for why this can't be hardcoded either way.
        /// </summary>
        private static async Task<SharedPositionSide?> ResolveOrderPositionSideAsync(IChildTradingClient client, string baseAsset, string quoteAsset, SharedPositionSide side, CancellationToken ct)
        {
            var mode = await client.GetPositionModeAsync(baseAsset, quoteAsset, ct);
            return mode == SharedPositionMode.HedgeMode ? side : (SharedPositionSide?)null;
        }

        private async Task<decimal?> PollForFillAsync(IChildTradingClient client, string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var attempts = _configuration.GetValue<int?>("Copytrading:FillPollAttempts") ?? 5;
            var delayMs = _configuration.GetValue<int?>("Copytrading:FillPollDelayMs") ?? 500;

            for (var i = 0; i < attempts; i++)
            {
                var order = await client.GetOrderAsync(baseAsset, quoteAsset, orderId, ct);
                if (order?.Status == SharedOrderStatus.Filled && order.AveragePrice != null)
                    return order.AveragePrice;

                await Task.Delay(delayMs, ct);
            }

            return null;
        }
    }
}
