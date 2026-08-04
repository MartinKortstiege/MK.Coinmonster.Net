using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Copytrading
{
    /// <summary>
    /// Records the Master's own trade lifecycle (MasterTrade rows) independent of any CopyLink/Child -
    /// hooked into CopyEngineService.ProcessEventAsync right after the event-type filter, before the
    /// per-link fan-out to CopyTradeExecutor, since EntryFilled/ExitFilled events reach that point
    /// regardless of whether the group has any enabled (or any) child links at all (MasterTrackerService
    /// starts a Master session from CopyGroupStatus.Active alone - see MasterTrackerService.
    /// ReconcileSessionsAsync). Mirrors CopyTradeExecutor's HandleEntryFilledAsync/HandleExitFilledAsync
    /// shape (FIFO matching on open rows for (CopyGroupId, Symbol, PositionSide), oldest first) but
    /// simplified: there's no Child order to place - the Master's own fill already happened on the
    /// exchange, this only records it for the performance dashboard.
    /// </summary>
    public class MasterTradeTracker
    {
        private readonly TrackerContext _dbContext;

        public MasterTradeTracker(TrackerContext dbContext)
        {
            _dbContext = dbContext;
        }

        public async Task HandleEntryFilledAsync(CopyGroup group, MasterEvent evt, CancellationToken ct)
        {
            var existing = await _dbContext.MasterTrades
                .SingleOrDefaultAsync(x => x.CopyGroupId == group.Id && x.ExchangeOrderId == evt.ExchangeOrderId, ct);
            if (existing != null)
                return; // duplicate/redelivered event - same dedup shape as CopyTradeExecutor.HandleEntryFilledAsync's own guard

            // PositionReconciliationService.TryOpportunisticAutomaticRecoveryAsync publishes a synthetic
            // EntryFilled event (ExchangeOrderId "reconcile-autorecovery|{symbol}|{side}|{qty}") purely to
            // nudge an out-of-sync Child to catch up to an ALREADY-open Master position - it is not a new
            // Master trade. Its dedup key changes every time the Master's position size changes (by design,
            // so it can refire), and it isn't deduped against a real MasterTrade already open for the same
            // symbol/side - so without this guard, every resize (and every simultaneously out-of-sync Child
            // link on the same group) recorded ANOTHER "new" MasterTrade for the same real position, at a
            // live price rather than the real entry price. Confirmed live on CoinTech02: 49 of that group's
            // MasterTrade rows were reconcile-autorecovery duplicates with no matching CopyTrade at all,
            // showing up as extra "unmatched" rows in the P&L/Order history reconciliation view.
            // Still recorded when nothing is open yet (a position missed entirely, e.g. during an outage) -
            // an approximate entry is better than the dashboard never showing it at all.
            if (evt.ExchangeOrderId.StartsWith("reconcile-autorecovery", StringComparison.Ordinal))
            {
                var alreadyOpen = await _dbContext.MasterTrades.AnyAsync(x =>
                    x.CopyGroupId == group.Id && x.Symbol == evt.Symbol && x.PositionSide == evt.PositionSide && x.Status == MasterTradeStatus.Open, ct);
                if (alreadyOpen)
                    return;
            }

            _dbContext.MasterTrades.Add(new MasterTrade
            {
                CopyGroupId = group.Id,
                ExchangeOrderId = evt.ExchangeOrderId,
                Symbol = evt.Symbol,
                BaseAsset = evt.BaseAsset,
                QuoteAsset = evt.QuoteAsset,
                Side = evt.PositionSide == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy,
                PositionSide = evt.PositionSide,
                Qty = evt.Qty,
                EntryPrice = evt.Price,
                Status = MasterTradeStatus.Open,
                CreatedAt = evt.Timestamp
            });
            await _dbContext.SaveChangesAsync(ct);
        }

        public async Task HandleExitFilledAsync(CopyGroup group, MasterEvent evt, CancellationToken ct)
        {
            var openTrades = await _dbContext.MasterTrades
                .Where(x => x.CopyGroupId == group.Id && x.Symbol == evt.Symbol && x.PositionSide == evt.PositionSide && x.Status == MasterTradeStatus.Open)
                .OrderBy(x => x.CreatedAt)
                .ToListAsync(ct);
            if (openTrades.Count == 0)
                return; // normal no-op - nothing tracked yet (e.g. group activated after this position was already open)

            var remainingQtyToClose = evt.Qty;
            foreach (var trade in openTrades)
            {
                if (remainingQtyToClose <= 0m)
                    break;

                var qtyForTrade = Math.Min(trade.Qty, remainingQtyToClose);
                if (qtyForTrade <= 0m)
                    continue;

                remainingQtyToClose -= qtyForTrade;
                var isFullyClosing = qtyForTrade >= trade.Qty;

                // evt.Price can be a literal 0 - MasterOrderClassifier.ClassifyPositionDiff's poll-based exit
                // synthesis falls back to "current.AverageOpenPrice ?? previous.AverageOpenPrice ?? 0m" when
                // neither snapshot has a price (confirmed live: happens for real despite that method's own
                // doc comment calling the path unreachable for Bybit). Treating 0 as a real fill price turned
                // "closed for free" into a fabricated ~-(EntryPrice*Qty) loss (or, on the short side, an
                // equally fabricated gain) - confirmed against CoinTech02's real Bybit export, where every
                // actual trade nets a small single-digit-dollar profit, not the ±$100+ swings this produced.
                // Since RealizedPnl accumulates across partial closes, one bad partial here also poisons the
                // running total on a trade whose LATER (and displayed) ExitPrice looks perfectly valid - so
                // skip both fields entirely on an unknown price rather than trying to "fix" them with a guess.
                // The position still closes for bookkeeping (Status/ClosedAt/ExitOrderId below), same
                // "can't evaluate right now, don't fabricate a number" contract used elsewhere in Copytrading.
                if (evt.Price > 0m)
                {
                    // Sign-corrected for direction - same convention/reasoning as CopyTradeExecutor's
                    // Child-side fix: a Short (opened via Sell) profits when price falls.
                    var direction = trade.Side == SharedOrderSide.Buy ? 1m : -1m;
                    var realizedPnlForClose = (evt.Price - trade.EntryPrice) * qtyForTrade * direction;
                    trade.RealizedPnl = (trade.RealizedPnl ?? 0m) + realizedPnlForClose;
                    trade.ExitPrice = evt.Price;
                }
                // May be a synthetic "{Symbol}|{PositionSide}|{UpdateTime}" key rather than a real exchange
                // order id when this exit was detected via the poll-based position-diff path instead of a
                // real order-fill event - see this field's own doc comment on MasterTrade. Stored as-is
                // either way; a live fee lookup against this value simply won't find a match for the
                // synthetic case, which the reconciliation feature treats as "approximate fee" rather than
                // trying to detect the synthetic shape itself here.
                trade.ExitOrderId = evt.ExchangeOrderId;
                trade.LastRealizedAt = evt.Timestamp;

                if (isFullyClosing)
                {
                    trade.Status = MasterTradeStatus.Closed;
                    trade.ClosedAt = evt.Timestamp;
                }
                else
                {
                    trade.Qty -= qtyForTrade;
                }
            }

            await _dbContext.SaveChangesAsync(ct);
        }

        /// <summary>
        /// Returns the currently-open MasterTrade.Id for (CopyGroupId, Symbol, PositionSide), creating a
        /// best-effort row (fallbackQty/fallbackPrice, same shape the bootstrap path already produced before
        /// this method existed) if genuinely none is open yet. Used by every CopyTrade-creation site
        /// (CopyTradeExecutor's event-driven/pending-entry/manual-sync paths, PositionReconciliationService's
        /// untracked-position bootstrap) to populate CopyTrade.MasterTradeId - a real FK, independent of
        /// whatever synthetic marker each of those paths happens to write into CopyTrade.MasterOrderId for
        /// its own idempotency purposes (BOOTSTRAP-..., CPY-... manual-sync ids, reconcile-autorecovery|...).
        /// See doc/Feature Copytrading/PLAN_MasterChild_Row_Linking.md for why the reconciliation view's join
        /// needed this instead of continuing to match on those synthetic strings.
        /// </summary>
        public async Task<int> FindOrCreateOpenMasterTradeIdAsync(int copyGroupId, string symbol, SharedPositionSide positionSide,
            string baseAsset, string quoteAsset, decimal fallbackQty, decimal fallbackPrice, CancellationToken ct)
        {
            var existing = await _dbContext.MasterTrades
                .Where(x => x.CopyGroupId == copyGroupId && x.Symbol == symbol && x.PositionSide == positionSide && x.Status == MasterTradeStatus.Open)
                .OrderByDescending(x => x.CreatedAt)
                .FirstOrDefaultAsync(ct);
            if (existing != null)
                return existing.Id;

            var trade = new MasterTrade
            {
                CopyGroupId = copyGroupId,
                // Never collides with a real exchange order id or any other synthetic marker already in use
                // (reconcile-autorecovery|..., BOOTSTRAP-...) - ticks makes every fallback row's id unique.
                ExchangeOrderId = $"linked-fallback|{symbol}|{positionSide}|{DateTime.UtcNow.Ticks}",
                Symbol = symbol,
                BaseAsset = baseAsset,
                QuoteAsset = quoteAsset,
                Side = positionSide == SharedPositionSide.Short ? SharedOrderSide.Sell : SharedOrderSide.Buy,
                PositionSide = positionSide,
                Qty = fallbackQty,
                EntryPrice = fallbackPrice,
                Status = MasterTradeStatus.Open,
                CreatedAt = DateTime.UtcNow
            };
            _dbContext.MasterTrades.Add(trade);
            await _dbContext.SaveChangesAsync(ct);
            return trade.Id;
        }
    }
}
