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

            // Daily-limit safety brake — count all CopyTrade rows for this link in the last 24h, including
            // Rejected ones (simpler query; a link generating lots of rejects still trips the brake).
            var since = DateTime.UtcNow.AddHours(-24);
            var count = await _dbContext.CopyTrades.CountAsync(x => x.CopyLinkId == link.Id && x.CreatedAt >= since, ct);
            var limit = _configuration.GetValue<int?>("Copytrading:DailyLinkTradeLimit") ?? 50;
            if (count > limit)
            {
                trade.Status = CopyTradeStatus.Rejected;
                trade.RejectReasonCode = "DailyLimit";
                await _copyJournal.LogAsync(group.UserId, group.Id, trade.Id, CopyJournalLevel.Warning, CopyJournalEventType.Rejected, before: null, after: new { trade.RejectReasonCode }, ct);

                group.Status = CopyGroupStatus.Paused;
                group.UpdatedAt = DateTime.UtcNow;
                await _copyJournal.LogAsync(group.UserId, group.Id, null, CopyJournalLevel.Warning, CopyJournalEventType.DailyLimitExceeded, before: null, after: new { LinkId = link.Id, count, limit }, ct);

                await _dbContext.SaveChangesAsync(ct);
                return;
            }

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

            string orderId;
            if (trade.ChildEntryOrderId != null)
            {
                // Resuming after a crash that happened after the order was placed and durably recorded
                // (see below) but before the fill-poll/Copied status was reached — reuse trade.ChildQty
                // as-is, do NOT recompute volume (symbol rules could have changed between attempts, and
                // recomputing would risk a ChildQty mismatch against the order actually placed).
                orderId = trade.ChildEntryOrderId;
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
                    var placeResult = await childClient.PlaceMarketOrderAsync(evt.BaseAsset, evt.QuoteAsset, SharedOrderSide.Buy, childQty, clientOrderId, evt.Price, ct);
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
                // Best-effort TP/SL cleanup — defensive only, full sync is US-6; never fail the close over this.
                if (trade.ChildTpOrderId != null)
                {
                    try { await childClient.CancelOrderAsync(evt.BaseAsset, evt.QuoteAsset, trade.ChildTpOrderId, ct); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Failed to cancel child TP order {OrderId} for trade {TradeId}", trade.ChildTpOrderId, trade.Id); }
                }
                if (trade.ChildSlOrderId != null)
                {
                    try { await childClient.CancelOrderAsync(evt.BaseAsset, evt.QuoteAsset, trade.ChildSlOrderId, ct); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Failed to cancel child SL order {OrderId} for trade {TradeId}", trade.ChildSlOrderId, trade.Id); }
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
                    var placeResult = await childClient.PlaceMarketOrderAsync(evt.BaseAsset, evt.QuoteAsset, SharedOrderSide.Sell, trade.ChildQty, clientOrderId, evt.Price, ct);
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
