using CryptoExchange.Net.Objects;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Copytrading.Simulator
{
    public class SimulatorChildTradingClientFactory : IChildTradingClientFactory
    {
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;

        public SimulatorChildTradingClientFactory(IDbContextFactory<TrackerContext> dbContextFactory)
        {
            _dbContextFactory = dbContextFactory;
        }

        // applySymbolMapping is handled by the wrapping MappingAwareChildTradingClientFactory - this raw
        // per-exchange factory always returns the unwrapped client, same as before this parameter existed.
        public IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode, bool applySymbolMapping = false)
            => new SimulatorChildTradingClient(_dbContextFactory, childAccount.Id, tradingMode);
    }

    /// <summary>
    /// IChildTradingClient for the "Simulator" pseudo-exchange - constructed for either the Master or a
    /// Child role, distinguished only by which UserApiKeyId this instance is built for (mirrors
    /// SdkChildTradingClient's own shape). Market orders fill instantly against whatever reference price the
    /// caller supplies (no real market to wait on - see PlaceMarketOrderAsync); Limit orders stay Open
    /// forever (Phase 1 doesn't simulate live price movement crossing a limit price). All state is
    /// DB-persisted (SimulatorOrder/SimulatorPosition/SimulatorBalance) rather than held in-memory, since a
    /// new instance is constructed per factory call - critically, this means SimulatorMasterEventSource's
    /// replay loop and any SimulatorChildTradingClient built for the same UserApiKeyId (Master or Child role)
    /// always observe the same position state, which PositionReconciliationService's Master-side
    /// IChildTradingClientFactory usage depends on to avoid spurious orphan/bootstrap detection.
    /// </summary>
    public class SimulatorChildTradingClient : IChildTradingClient
    {
        // Arbitrary "playground" starting balance, lazily created on first read if none exists yet - Phase 1
        // has no balance-seeding UI. Generous enough that simulated position sizing essentially never hits a
        // margin constraint (Simulator has no real margin/liquidation modeling at all in Phase 1).
        private const decimal DefaultStartingBalance = 100000m;

        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly int _userApiKeyId;
        private readonly TradingMode _tradingMode;

        public SimulatorChildTradingClient(IDbContextFactory<TrackerContext> dbContextFactory, int userApiKeyId, TradingMode tradingMode)
        {
            _dbContextFactory = dbContextFactory;
            _userApiKeyId = userApiKeyId;
            _tradingMode = tradingMode;
        }

        public async Task<IReadOnlyList<SymbolRules>> GetAllSymbolRulesAsync(CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var symbols = await db.SimulatorPlanEntries
                .Select(x => new { x.Symbol, x.BaseAsset, x.QuoteAsset })
                .Distinct()
                .ToListAsync(ct);

            // Fully permissive (Trading=true, no min-qty/notional/step limits) - Phase 1 has no real exchange
            // to source trading rules from, and the complete symbol universe for a replay run is exactly
            // whatever's been imported into an Ablaufplan. A missing match here would hard-reject order
            // placement in VolumeCalculator.CalculateAsync, which a Simulator run must never do.
            return symbols.Select(x => new SymbolRules(x.BaseAsset, x.QuoteAsset, true, null, null, null, null)).ToList();
        }

        public async Task<HttpResult<string>> PlaceMarketOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, string clientOrderId, decimal? referencePrice, bool reduceOnly, SharedPositionSide? positionSide, CancellationToken ct, decimal? slippageTolerancePct = null)
        {
            var resolvedPositionSide = positionSide ?? (side == SharedOrderSide.Buy ? SharedPositionSide.Long : SharedPositionSide.Short);
            return await PlaceAndFillAsync(baseAsset, quoteAsset, side, quantity, clientOrderId, referencePrice ?? 0m, reduceOnly, resolvedPositionSide, SharedOrderType.Market, fill: true, ct);
        }

        public async Task<HttpResult<string>> PlaceLimitOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, decimal price, string clientOrderId, SharedPositionSide? positionSide, CancellationToken ct)
        {
            var resolvedPositionSide = positionSide ?? (side == SharedOrderSide.Buy ? SharedPositionSide.Long : SharedPositionSide.Short);
            return await PlaceAndFillAsync(baseAsset, quoteAsset, side, quantity, clientOrderId, price, false, resolvedPositionSide, SharedOrderType.Limit, fill: false, ct);
        }

        private async Task<HttpResult<string>> PlaceAndFillAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, string clientOrderId, decimal price, bool reduceOnly, SharedPositionSide positionSide, SharedOrderType type, bool fill, CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var symbol = $"{baseAsset}{quoteAsset}";

            var order = new SimulatorOrder
            {
                UserApiKeyId = _userApiKeyId,
                OrderId = Guid.NewGuid().ToString("N"),
                ClientOrderId = clientOrderId,
                Symbol = symbol,
                BaseAsset = baseAsset,
                QuoteAsset = quoteAsset,
                Side = side,
                PositionSide = positionSide,
                Type = type,
                Quantity = quantity,
                Price = price,
                Status = fill ? SharedOrderStatus.Filled : SharedOrderStatus.Open,
                AveragePrice = fill ? price : null,
                CreatedAt = DateTime.UtcNow
            };
            db.SimulatorOrders.Add(order);

            if (fill)
                await ApplyFillToPositionAsync(db, _userApiKeyId, symbol, baseAsset, quoteAsset, positionSide, quantity, price, reduceOnly, ct);

            await db.SaveChangesAsync(ct);
            return Success(order.OrderId);
        }

        private static async Task ApplyFillToPositionAsync(TrackerContext db, int userApiKeyId, string symbol, string baseAsset, string quoteAsset, SharedPositionSide positionSide, decimal quantity, decimal price, bool reduceOnly, CancellationToken ct)
        {
            var position = await db.SimulatorPositions.SingleOrDefaultAsync(x => x.UserApiKeyId == userApiKeyId && x.Symbol == symbol && x.PositionSide == positionSide, ct);
            if (position == null)
            {
                position = new SimulatorPosition { UserApiKeyId = userApiKeyId, Symbol = symbol, PositionSide = positionSide };
                db.SimulatorPositions.Add(position);
            }

            if (reduceOnly)
            {
                // AverageOpenPrice is left as-is while any quantity remains - a partial close doesn't change
                // the cost basis of what's still open, same convention MasterTradeTracker/CopyTrade use.
                position.Qty = Math.Max(0m, position.Qty - quantity);
            }
            else
            {
                var newQty = position.Qty + quantity;
                position.AverageOpenPrice = newQty > 0
                    ? (position.Qty * position.AverageOpenPrice + quantity * price) / newQty
                    : price;
                position.Qty = newQty;
            }
            position.UpdatedAt = DateTime.UtcNow;
            _ = baseAsset; _ = quoteAsset; // kept for signature symmetry/future use (e.g. per-asset balance updates)
        }

        public async Task<ChildOrderSnapshot?> GetOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var order = await db.SimulatorOrders.SingleOrDefaultAsync(x => x.UserApiKeyId == _userApiKeyId && x.OrderId == orderId, ct);
            return order == null ? null : ToSnapshot(order);
        }

        public async Task<IReadOnlyList<ChildOrderSnapshot>> GetOpenOrdersAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var symbol = $"{baseAsset}{quoteAsset}";
            var orders = await db.SimulatorOrders
                .Where(x => x.UserApiKeyId == _userApiKeyId && x.Symbol == symbol && x.Status != SharedOrderStatus.Filled && x.Status != SharedOrderStatus.Canceled)
                .ToListAsync(ct);
            return orders.Select(ToSnapshot).ToList();
        }

        public async Task<IReadOnlyList<ChildOrderSnapshot>> GetAllOpenOrdersAsync(CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var orders = await db.SimulatorOrders
                .Where(x => x.UserApiKeyId == _userApiKeyId && x.Status != SharedOrderStatus.Filled && x.Status != SharedOrderStatus.Canceled)
                .ToListAsync(ct);
            return orders.Select(ToSnapshot).ToList();
        }

        public async Task<bool> CancelOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var order = await db.SimulatorOrders.SingleOrDefaultAsync(x => x.UserApiKeyId == _userApiKeyId && x.OrderId == orderId, ct);
            if (order == null)
                return false;

            order.Status = SharedOrderStatus.Canceled;
            await db.SaveChangesAsync(ct);
            return true;
        }

        public async Task<IReadOnlyList<SharedPosition>> GetPositionsAsync(CancellationToken ct)
        {
            if (_tradingMode == TradingMode.Spot)
                return [];

            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var positions = await db.SimulatorPositions.Where(x => x.UserApiKeyId == _userApiKeyId && x.Qty != 0).ToListAsync(ct);
            return positions.Select(ToSharedPosition).ToList();
        }

        private static SharedPosition ToSharedPosition(SimulatorPosition x) => new(null!, x.Symbol, x.Qty, x.UpdatedAt)
        {
            AverageOpenPrice = x.AverageOpenPrice,
            PositionSide = x.PositionSide,
            PositionMode = SharedPositionMode.OneWay,
            TakeProfitPrice = x.TakeProfitPrice,
            StopLossPrice = x.StopLossPrice,
            Leverage = x.Leverage
        };

        // No real exchange to reject this - always succeeds, storing the value against the fake position (if
        // one exists yet) so a subsequent GetPositionsAsync reflects it, same round-tripping SetPositionTpSlAsync
        // above already does for TakeProfitPrice/StopLossPrice.
        public async Task<HttpResult<decimal>> SetLeverageAsync(string baseAsset, string quoteAsset, decimal leverage, SharedPositionSide? positionSide, CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var symbol = $"{baseAsset}{quoteAsset}";
            var resolvedPositionSide = positionSide ?? SharedPositionSide.Long;
            var position = await db.SimulatorPositions.SingleOrDefaultAsync(x => x.UserApiKeyId == _userApiKeyId && x.Symbol == symbol && x.PositionSide == resolvedPositionSide, ct);
            if (position != null)
            {
                position.Leverage = leverage;
                await db.SaveChangesAsync(ct);
            }

            return new HttpResult<decimal>("Simulator", leverage, null);
        }

        public async Task<HttpResult<string>> SetPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, decimal triggerPrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var symbol = $"{baseAsset}{quoteAsset}";
            var position = await db.SimulatorPositions.SingleOrDefaultAsync(x => x.UserApiKeyId == _userApiKeyId && x.Symbol == symbol && x.PositionSide == positionSide, ct);
            if (position == null)
                return Success(string.Empty); // nothing open to attach a TP/SL to - not an error the caller needs to react to

            if (isTakeProfit)
                position.TakeProfitPrice = triggerPrice;
            else
                position.StopLossPrice = triggerPrice;
            await db.SaveChangesAsync(ct);

            return Success(string.Empty); // mirrors Bybit's real adapter - no separate order id for a position-level TP/SL
        }

        // No native trailing-stop concept in the Simulator - Phase 1 doesn't model exchange-side trailing.
        public bool SupportsNativeTrailingStop => false;

        public Task<HttpResult<string>> SetNativeTrailingStopAsync(string baseAsset, string quoteAsset, decimal? trailingDistance, decimal? activePrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
            => throw new NotSupportedException("Simulator has no native trailing-stop position attribute - check SupportsNativeTrailingStop before calling this.");

        public async Task<bool> CancelPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var symbol = $"{baseAsset}{quoteAsset}";
            var position = await db.SimulatorPositions.SingleOrDefaultAsync(x => x.UserApiKeyId == _userApiKeyId && x.Symbol == symbol && x.PositionSide == positionSide, ct);
            if (position == null)
                return true; // nothing open - treat as already-cleared success, same convention as FakeChildTradingClient

            if (isTakeProfit)
                position.TakeProfitPrice = null;
            else
                position.StopLossPrice = null;
            await db.SaveChangesAsync(ct);
            return true;
        }

        // Phase 1 doesn't model Hedge mode for Simulator accounts - always OneWay, and switching is always
        // refused (safe fail-open, matches TrySetHedgeModeAsync's documented "leaves the account as it was"
        // contract). Keeps position tracking to one row per (Symbol, PositionSide) unambiguous.
        public Task<SharedPositionMode> GetPositionModeAsync(string baseAsset, string quoteAsset, CancellationToken ct)
            => Task.FromResult(SharedPositionMode.OneWay);

        public Task<bool> TrySetHedgeModeAsync(string baseAsset, string quoteAsset, CancellationToken ct)
            => Task.FromResult(false);

        // Display-only, never used for order placement/sizing (see the interface's own doc comment) - not
        // modeled for Simulator in Phase 1, same "untested feature" gap FakeChildTradingClient already has.
        public Task<IReadOnlyDictionary<(string Symbol, SharedPositionSide Side), SharedMarginMode>> GetPositionMarginModesAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyDictionary<(string, SharedPositionSide), SharedMarginMode>>(new Dictionary<(string, SharedPositionSide), SharedMarginMode>());

        public async Task<decimal?> GetLastPriceAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            // No live ticker to ask - falls back to the most recent recorded plan price for this symbol
            // (across any plan), matching Phase 1's "reuse the Master's own recorded price" decision.
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var symbol = $"{baseAsset}{quoteAsset}";
            var latest = await db.SimulatorPlanEntries
                .Where(x => x.Symbol == symbol)
                .OrderByDescending(x => x.Timestamp)
                .Select(x => (decimal?)x.Price)
                .FirstOrDefaultAsync(ct);
            return latest;
        }

        // No bulk ticker source to speak of - Simulator's "prices" are just recorded plan entries, so this
        // falls back to GetLastPriceAsync per requested symbol rather than a real batched call.
        public async Task<IReadOnlyDictionary<string, decimal>> GetLastPricesAsync(IReadOnlyList<(string BaseAsset, string QuoteAsset)> symbols, CancellationToken ct)
        {
            var result = new Dictionary<string, decimal>();
            foreach (var (baseAsset, quoteAsset) in symbols)
            {
                var price = await GetLastPriceAsync(baseAsset, quoteAsset, ct);
                if (price != null)
                    result[$"{baseAsset}{quoteAsset}"] = price.Value;
            }
            return result;
        }

        // No real per-symbol Market-order cap to enforce for a Simulator account.
        public Task<decimal?> GetMaxMarketOrderQuantityAsync(string baseAsset, string quoteAsset, CancellationToken ct)
            => Task.FromResult<decimal?>(null);

        public async Task<decimal?> GetTotalEquityAsync(CancellationToken ct)
            => (await GetAccountBalanceSummaryAsync(ct))?.Equity;

        public async Task<ChildAccountBalanceSummary?> GetAccountBalanceSummaryAsync(CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var balance = await db.SimulatorBalances.SingleOrDefaultAsync(x => x.UserApiKeyId == _userApiKeyId, ct);
            if (balance == null)
            {
                balance = new SimulatorBalance
                {
                    UserApiKeyId = _userApiKeyId,
                    Equity = DefaultStartingBalance,
                    WalletBalance = DefaultStartingBalance,
                    AvailableMargin = DefaultStartingBalance,
                    UpdatedAt = DateTime.UtcNow
                };
                db.SimulatorBalances.Add(balance);
                await db.SaveChangesAsync(ct);
            }

            return new ChildAccountBalanceSummary(balance.Equity, balance.WalletBalance, balance.AvailableMargin, null);
        }

        // Phase 1 doesn't maintain a closed-trade ledger for Simulator accounts (out of the Copytrading-replay
        // pipeline's scope - this only affects the Futures Dashboard, which will show no historical trades for
        // a Simulator tile). Empty-success, not null-failure, so FuturesTradeSyncService doesn't log a
        // spurious sync-failure warning for what is actually just "nothing to report".
        public Task<(IReadOnlyList<ClosedPnlEntry>? Items, string? NextCursor)> GetClosedPnlAsync(DateTime startTime, DateTime endTime, string? cursor, CancellationToken ct)
            => Task.FromResult<(IReadOnlyList<ClosedPnlEntry>?, string?)>((Array.Empty<ClosedPnlEntry>(), null));

        private static ChildOrderSnapshot ToSnapshot(SimulatorOrder order) => new(order.OrderId, order.ClientOrderId, order.Status, order.AveragePrice,
            order.Status == SharedOrderStatus.Filled ? order.Quantity : null, order.Type, order.Price, order.Quantity,
            new SharedSymbol(TradingMode.PerpetualLinear, order.BaseAsset, order.QuoteAsset));

        private static HttpResult<string> Success(string orderId) =>
            new HttpResult<string>("Simulator", orderId, null);
    }
}
