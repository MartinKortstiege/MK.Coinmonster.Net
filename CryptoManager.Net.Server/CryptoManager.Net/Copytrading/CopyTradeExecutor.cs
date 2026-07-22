using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Copytrading
{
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

        public CopyTradeExecutor(
            TrackerContext dbContext,
            ICopyJournal copyJournal,
            IAccountResolver accountResolver,
            IChildTradingClientFactory clientFactory,
            VolumeCalculator volumeCalculator,
            IConfiguration configuration,
            ILogger<CopyTradeExecutor> logger)
        {
            _dbContext = dbContext;
            _copyJournal = copyJournal;
            _accountResolver = accountResolver;
            _clientFactory = clientFactory;
            _volumeCalculator = volumeCalculator;
            _configuration = configuration;
            _logger = logger;
        }

        public async Task HandleEntryFilledAsync(int groupId, int linkId, MasterEvent evt, bool isFollowupBuildout, CancellationToken ct)
        {
            var link = await _dbContext.CopyLinks.Include(x => x.CopyGroup).SingleOrDefaultAsync(x => x.Id == linkId, ct);
            if (link == null || !link.Enabled)
                return;

            var group = link.CopyGroup;

            var trade = await _dbContext.CopyTrades.SingleOrDefaultAsync(x => x.CopyLinkId == link.Id && x.MasterOrderId == evt.ExchangeOrderId, ct);
            if (trade != null && trade.Status != CopyTradeStatus.Pending)
            {
                // Already-finished trade for this exact master order — a redelivered/duplicate event.
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Rejected, before: null, after: new { Reason = "DuplicateEvent" }, ct);
                return;
            }

            if (trade == null)
            {
                trade = new CopyTrade
                {
                    CopyLinkId = link.Id,
                    MasterOrderId = evt.ExchangeOrderId,
                    Symbol = evt.Symbol,
                    BaseAsset = evt.BaseAsset,
                    QuoteAsset = evt.QuoteAsset,
                    Side = SharedOrderSide.Buy,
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

            if (await CheckAndApplyDailyLimitBrakeAsync(group, link, trade, ct))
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

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode);
            var cacheKey = $"{childAccount.Exchange}:{group.MasterTradingMode}";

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
                    var placeResult = await childClient.PlaceMarketOrderAsync(evt.BaseAsset, evt.QuoteAsset, SharedOrderSide.Buy, childQty, clientOrderId, evt.Price, reduceOnly: false, ct);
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
                    var escalationResult = await childClient.PlaceMarketOrderAsync(evt.BaseAsset, evt.QuoteAsset, SharedOrderSide.Buy, trade.ChildQty, marketClientOrderId, evt.Price, reduceOnly: false, ct);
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

        public async Task HandleExitFilledAsync(int groupId, int linkId, MasterEvent evt, CancellationToken ct)
        {
            var link = await _dbContext.CopyLinks.Include(x => x.CopyGroup).SingleOrDefaultAsync(x => x.Id == linkId, ct);
            if (link == null || !link.Enabled)
                return;

            var group = link.CopyGroup;

            var openTrades = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == link.Id && x.Symbol == evt.Symbol && x.Status == CopyTradeStatus.Copied)
                .ToListAsync(ct);
            if (openTrades.Count == 0)
                return; // normal no-op: nothing open on this child for this symbol (link added after entry, or entry was rejected)

            var childAccount = await _accountResolver.ResolveAsync(group.UserId, link.ChildAccountId, ct);
            if (childAccount == null)
            {
                _logger.LogError("CopyTradeExecutor: child account {AccountId} not found for link {LinkId}", link.ChildAccountId, link.Id);
                return;
            }

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode);

            foreach (var trade in openTrades)
            {
                // Best-effort TP/SL cleanup — defensive only, never fail the close over this. Most exchanges
                // (Bybit included) clear a position's own TP/SL automatically once the position itself is
                // closed, but this covers the ones that don't and clears our own bookkeeping either way.
                // Position-based (Prompt 2.3's SetPositionTpSlAsync/CancelPositionTpSlAsync), gated on
                // TpPrice/SlPrice — NOT the old CancelOrderAsync(ChildTpOrderId) call this used to be: for
                // exchanges like Bybit whose TP/SL isn't a separate order, ChildTpOrderId is an empty string
                // (see SdkChildTradingClient.SetPositionTpSlAsync), so CancelOrderAsync would silently do
                // nothing. Skipped implicitly for Spot - HandleTpSlEventAsync never sets TpPrice/SlPrice there.
                if (trade.TpPrice != null)
                {
                    try { await childClient.CancelPositionTpSlAsync(evt.BaseAsset, evt.QuoteAsset, isTakeProfit: true, ct); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Failed to cancel child TP for trade {TradeId}", trade.Id); }
                }
                if (trade.SlPrice != null)
                {
                    try { await childClient.CancelPositionTpSlAsync(evt.BaseAsset, evt.QuoteAsset, isTakeProfit: false, ct); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Failed to cancel child SL for trade {TradeId}", trade.Id); }
                }

                var clientOrderId = CopyOrderIds.Build(link.Id, CopyOrderTag.Exit, trade.Id);
                var openOrders = await childClient.GetOpenOrdersAsync(evt.BaseAsset, evt.QuoteAsset, ct);
                var existing = openOrders.FirstOrDefault(x => x.ClientOrderId == clientOrderId);

                string orderId;
                if (existing != null)
                {
                    orderId = existing.OrderId;
                }
                else
                {
                    // Close exactly what was actually recorded as bought, not a freshly-recomputed
                    // evt.Qty*Factor (which could drift from what's actually held after rounding).
                    // reduceOnly: true is the critical safety net here - if trade.ChildQty is ever even
                    // slightly off from what's actually held (rounding drift, a redelivered event), this
                    // makes the exchange clamp/reject the order instead of flipping the position to the
                    // opposite side. Confirmed via live testing: without it, exactly that happened.
                    var placeResult = await childClient.PlaceMarketOrderAsync(evt.BaseAsset, evt.QuoteAsset, SharedOrderSide.Sell, trade.ChildQty, clientOrderId, evt.Price, reduceOnly: true, ct);
                    if (!placeResult.Success)
                    {
                        await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Error, CopyJournalEventType.Error, before: null, after: new { Reason = "ExitPlaceOrderFailed", Message = placeResult.Error?.Message }, ct);
                        continue; // don't block other open trades for this link
                    }
                    orderId = placeResult.Data!;
                }

                var exitPrice = await PollForFillAsync(childClient, evt.BaseAsset, evt.QuoteAsset, orderId, ct);

                trade.Status = CopyTradeStatus.Closed;
                trade.ClosedAt = DateTime.UtcNow;

                decimal? realizedPnl = exitPrice != null && trade.ChildEntryPrice != null
                    ? (exitPrice.Value - trade.ChildEntryPrice.Value) * trade.ChildQty
                    : null;

                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Info, CopyJournalEventType.Closed,
                    before: null, after: new { ExitPrice = exitPrice, RealizedPnl = realizedPnl }, ct);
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
        /// MasterOrderClassifier.ClassifySpotTriggerOrder) and isn't mirrored here. CopyLink's MaxSlPct/
        /// TrailingSlPct/MinProfitRatePct/MinProfitAmount and CopyTradeSlMode.EngineManaged are a distinct,
        /// larger per-link risk-management override feature — not built here either; every CopyTrade this
        /// method touches stays in the default Native mode (verbatim Master mirroring).
        /// </summary>
        public async Task HandleTpSlEventAsync(int groupId, int linkId, MasterEvent evt, CancellationToken ct)
        {
            var link = await _dbContext.CopyLinks.Include(x => x.CopyGroup).SingleOrDefaultAsync(x => x.Id == linkId, ct);
            if (link == null || !link.Enabled)
                return;

            var group = link.CopyGroup;
            if (group.MasterTradingMode == TradingMode.Spot)
                return; // Spot TP/SL is a different mechanism, not mirrored here - see method doc comment.

            var openTrades = await _dbContext.CopyTrades
                .Where(x => x.CopyLinkId == link.Id && x.Symbol == evt.Symbol && x.Status == CopyTradeStatus.Copied)
                .ToListAsync(ct);
            if (openTrades.Count == 0)
                return; // nothing open on this child for this symbol to attach a TP/SL to

            var childAccount = await _accountResolver.ResolveAsync(group.UserId, link.ChildAccountId, ct);
            if (childAccount == null)
            {
                _logger.LogError("CopyTradeExecutor: child account {AccountId} not found for link {LinkId}", link.ChildAccountId, link.Id);
                return;
            }

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode);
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

                var cancelled = await childClient.CancelPositionTpSlAsync(evt.BaseAsset, evt.QuoteAsset, isTakeProfit, ct);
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

            var setResult = await childClient.SetPositionTpSlAsync(evt.BaseAsset, evt.QuoteAsset, isTakeProfit, childTriggerPrice, ct);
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
                before: null, after: new { Side = side, MasterPrice = evt.Price, MasterEntryPrice = evt.MasterEntryPrice, ChildPrice = childTriggerPrice, ChildEntryPrice = referenceTrade.ChildEntryPrice }, ct);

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

            if (trade == null)
            {
                trade = new CopyTrade
                {
                    CopyLinkId = link.Id,
                    MasterOrderId = evt.ExchangeOrderId,
                    Symbol = evt.Symbol,
                    BaseAsset = evt.BaseAsset,
                    QuoteAsset = evt.QuoteAsset,
                    Side = SharedOrderSide.Buy,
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

            if (await CheckAndApplyDailyLimitBrakeAsync(group, link, trade, ct))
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

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode);
            var cacheKey = $"{childAccount.Exchange}:{group.MasterTradingMode}";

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
                var placeResult = await childClient.PlaceLimitOrderAsync(evt.BaseAsset, evt.QuoteAsset, SharedOrderSide.Buy, childQty, evt.Price, clientOrderId, ct);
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

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode);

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
                var placeResult = await childClient.PlaceLimitOrderAsync(evt.BaseAsset, evt.QuoteAsset, SharedOrderSide.Buy, childQty, evt.Price, clientOrderId, ct);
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

            var childClient = _clientFactory.Create(childAccount, group.MasterTradingMode);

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

        /// <summary>Daily-limit safety brake, shared by HandleEntryFilledAsync and HandleEntryOrderPlacedAsync — counts all CopyTrade rows for this link in the last 24h (including Rejected ones; a link generating lots of rejects still trips the brake). Returns true (trade Rejected, group Paused, already saved) if the caller should stop.</summary>
        private async Task<bool> CheckAndApplyDailyLimitBrakeAsync(CopyGroup group, CopyLink link, CopyTrade trade, CancellationToken ct)
        {
            var since = DateTime.UtcNow.AddHours(-24);
            var count = await _dbContext.CopyTrades.CountAsync(x => x.CopyLinkId == link.Id && x.CreatedAt >= since, ct);
            var limit = _configuration.GetValue<int?>("Copytrading:DailyLinkTradeLimit") ?? 50;
            if (count <= limit)
                return false;

            trade.Status = CopyTradeStatus.Rejected;
            trade.RejectReasonCode = "DailyLimit";
            await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Warning, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode }, ct);

            group.Status = CopyGroupStatus.Paused;
            group.UpdatedAt = DateTime.UtcNow;
            await _copyJournal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Warning, CopyJournalEventType.DailyLimitExceeded, before: null, after: new { LinkId = link.Id, count, limit }, ct);

            await _dbContext.SaveChangesAsync(ct);
            return true;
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
