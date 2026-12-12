using CryptoExchange.Net.Objects;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Server.Tests.TestUtilities
{
    public class FakeOrder
    {
        public required string OrderId { get; init; }
        public string? ClientOrderId { get; init; }
        public required string BaseAsset { get; init; }
        public required string QuoteAsset { get; init; }
        public SharedOrderSide Side { get; init; }
        public SharedPositionSide? PositionSide { get; init; }
        public decimal Quantity { get; init; }
        public decimal? Price { get; init; }
        public SharedOrderType Type { get; init; } = SharedOrderType.Market;
        public SharedOrderStatus Status { get; set; }
        public decimal? AveragePrice { get; set; }
        public decimal? SlippageTolerancePct { get; init; }
    }

    /// <summary>
    /// Shared state, deliberately outlives any single FakeChildTradingClientFactory instance — lets tests
    /// simulate a process restart by constructing a *second* factory/executor set against the same state.
    /// </summary>
    public class FakeExchangeState
    {
        public List<SymbolRules> Rules { get; } = new();
        public List<FakeOrder> Orders { get; } = new();
        /// <summary>Simulated open Futures positions, keyed by whichever account (Master or Child) a
        /// FakeChildTradingClient was created for — see FakeChildTradingClientFactory.</summary>
        public Dictionary<int, List<SharedPosition>> PositionsByAccountId { get; } = new();
        public bool AutoFill { get; set; } = true;
        /// <summary>Null by default (GetLastPriceAsync returns null, exercising the AverageOpenPrice fallback) - set to simulate a live ticker price.</summary>
        public decimal? LastPrice { get; set; }
        /// <summary>Per-symbol prices for GetLastPricesAsync (the bulk ticker call, keyed by raw "BTCUSDT"-style
        /// symbol) - independent of the single-symbol LastPrice above, since the bulk endpoint needs a
        /// different price per row to be a meaningful test.</summary>
        public Dictionary<string, decimal> PricesBySymbol { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Null by default (no limit enforced/known - a manual sync always places a single order). Set to simulate Bybit's per-symbol Market-order cap and exercise SyncChildToMasterAsync's order-splitting.</summary>
        public decimal? MaxMarketOrderQuantity { get; set; }
        public bool NextPlaceShouldFail { get; set; }
        /// <summary>Null by default. Set to N to fail exactly the Nth PlaceMarketOrderAsync call (1-based, cumulative across this state's lifetime) instead of NextPlaceShouldFail's "next call" - needed to test a middle chunk failing in SyncChildToMasterAsync's order-splitting, where earlier chunks must succeed first.</summary>
        public int? FailPlaceOrderCallNumber { get; set; }
        internal int PlaceOrderCallCount;
        public bool NextTpSlSetShouldFail { get; set; }
        /// <summary>Set to make the next CancelPositionTpSlAsync call return false (simulated exchange-side
        /// cancel failure) - mirrors NextTpSlSetShouldFail for the cancel path, used to test that a failed
        /// cancel must never be treated as if it succeeded.</summary>
        public bool NextCancelTpSlShouldFail { get; set; }
        /// <summary>Global for simplicity (real exchanges configure this per symbol - SharedPositionModeSelection.PerSymbol) - tests that need a Hedge-mode account set this to SharedPositionMode.HedgeMode.</summary>
        public SharedPositionMode PositionMode { get; set; } = SharedPositionMode.OneWay;
        public int GetAllSymbolRulesCallCount;
        public int SetPositionTpSlCallCount;
        public int CancelPositionTpSlCallCount;
        /// <summary>False by default (no native trailing-stop support, matching every non-Bybit exchange) -
        /// set true to simulate a Bybit-Linear-Futures account for SupportsNativeTrailingStop/
        /// SetNativeTrailingStopAsync tests.</summary>
        public bool SupportsNativeTrailingStop { get; set; }
        public int SetNativeTrailingStopCallCount;
        /// <summary>Every SetNativeTrailingStopAsync call made, in order - both values null means a clear.</summary>
        public List<(string BaseAsset, string QuoteAsset, decimal? TrailingDistance, decimal? ActivePrice)> NativeTrailingStopCalls { get; } = new();
        public bool NextNativeTrailingStopShouldFail { get; set; }
        public bool NextSetLeverageShouldFail;
        /// <summary>Every SetLeverageAsync call made across every FakeChildTradingClient sharing this state,
        /// in order - lets tests assert leverage was (or wasn't) applied, and with which capped value,
        /// without needing to inspect exchange-side position state.</summary>
        public List<(int AccountId, string BaseAsset, string QuoteAsset, decimal Leverage, SharedPositionSide? PositionSide)> SetLeverageCalls { get; } = new();

        /// <summary>Simulated total account equity, keyed by account id like PositionsByAccountId - null by
        /// default (GetTotalEquityAsync returns null, exercising the "can't evaluate" path). Set per account
        /// for EquityGuardService tests.</summary>
        public Dictionary<int, decimal?> EquityByAccountId { get; } = new();

        /// <summary>Simulated full account-balance summary, keyed by account id - null/absent by default
        /// (GetAccountBalanceSummaryAsync returns null, exercising the "call failed" path). Set per account
        /// for the Copytrading child dashboard tests.</summary>
        public Dictionary<int, ChildAccountBalanceSummary?> BalanceSummaryByAccountId { get; } = new();

        /// <summary>Simulated Bybit Closed PnL history, keyed by account id - GetClosedPnlAsync returns all
        /// entries whose CloseTime is &gt;= the requested startTime, in one page (no cursor pagination
        /// simulated - tests seed however many rows they need). Absent key means "call failed" (null Items),
        /// same convention as BalanceSummaryByAccountId's absent-key handling elsewhere.</summary>
        public Dictionary<int, List<ClosedPnlEntry>> ClosedPnlByAccountId { get; } = new();

        /// <summary>Every GetClosedPnlAsync call's requested startTime, in order - lets
        /// FuturesTradeSyncService tests assert the watermark actually advances between sync calls instead
        /// of always requesting from the same (or an unbounded) point.</summary>
        public List<DateTime?> ClosedPnlStartTimeCallLog { get; } = new();

        private int _nextOrderId = 1;
        public string NextOrderId() => (_nextOrderId++).ToString();

        public List<SharedPosition> PositionsFor(int accountId)
        {
            if (!PositionsByAccountId.TryGetValue(accountId, out var positions))
            {
                positions = new List<SharedPosition>();
                PositionsByAccountId[accountId] = positions;
            }
            return positions;
        }
    }

    public class FakeChildTradingClient : IChildTradingClient
    {
        private readonly FakeExchangeState _state;
        private readonly int _accountId;

        public FakeChildTradingClient(FakeExchangeState state, int accountId = 0)
        {
            _state = state;
            _accountId = accountId;
        }

        public Task<IReadOnlyList<SymbolRules>> GetAllSymbolRulesAsync(CancellationToken ct)
        {
            _state.GetAllSymbolRulesCallCount++;
            return Task.FromResult<IReadOnlyList<SymbolRules>>(_state.Rules.ToList());
        }

        public Task<HttpResult<string>> PlaceMarketOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, string clientOrderId, decimal? referencePrice, bool reduceOnly, SharedPositionSide? positionSide, CancellationToken ct, decimal? slippageTolerancePct = null)
        {
            _state.PlaceOrderCallCount++;
            if (_state.NextPlaceShouldFail)
            {
                _state.NextPlaceShouldFail = false;
                return Task.FromResult(Failure(ArgumentError.Invalid("Balance", "Simulated insufficient balance")));
            }
            if (_state.FailPlaceOrderCallNumber == _state.PlaceOrderCallCount)
                return Task.FromResult(Failure(ArgumentError.Invalid("Balance", "Simulated failure on a specific chunk")));

            var order = new FakeOrder
            {
                OrderId = _state.NextOrderId(),
                ClientOrderId = clientOrderId,
                BaseAsset = baseAsset,
                QuoteAsset = quoteAsset,
                Side = side,
                PositionSide = positionSide,
                Quantity = quantity,
                Status = _state.AutoFill ? SharedOrderStatus.Filled : SharedOrderStatus.Open,
                AveragePrice = _state.AutoFill ? (referencePrice ?? 0m) : null,
                SlippageTolerancePct = slippageTolerancePct
            };
            _state.Orders.Add(order);

            return Task.FromResult(Success(order.OrderId));
        }

        public Task<HttpResult<string>> PlaceLimitOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, decimal price, string clientOrderId, SharedPositionSide? positionSide, CancellationToken ct)
        {
            if (_state.NextPlaceShouldFail)
            {
                _state.NextPlaceShouldFail = false;
                return Task.FromResult(Failure(ArgumentError.Invalid("Balance", "Simulated insufficient balance")));
            }

            // Always stays Open regardless of AutoFill - unlike a Market order, a real Limit order only
            // fills once the price actually reaches it, which this fake doesn't simulate via price movement.
            // Tests that need "the mirrored Limit order eventually filled too" flip FakeOrder.Status directly.
            var order = new FakeOrder
            {
                OrderId = _state.NextOrderId(),
                ClientOrderId = clientOrderId,
                BaseAsset = baseAsset,
                QuoteAsset = quoteAsset,
                Side = side,
                PositionSide = positionSide,
                Quantity = quantity,
                Price = price,
                Type = SharedOrderType.Limit,
                Status = SharedOrderStatus.Open
            };
            _state.Orders.Add(order);

            return Task.FromResult(Success(order.OrderId));
        }

        public Task<ChildOrderSnapshot?> GetOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var order = _state.Orders.FirstOrDefault(x => x.OrderId == orderId);
            return Task.FromResult(order == null ? null : ToSnapshot(order));
        }

        public Task<IReadOnlyList<ChildOrderSnapshot>> GetOpenOrdersAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            IReadOnlyList<ChildOrderSnapshot> open = _state.Orders
                .Where(x => x.BaseAsset == baseAsset && x.QuoteAsset == quoteAsset && x.Status != SharedOrderStatus.Filled && x.Status != SharedOrderStatus.Canceled)
                .Select(ToSnapshot)
                .ToList();
            return Task.FromResult(open);
        }

        public Task<IReadOnlyList<ChildOrderSnapshot>> GetAllOpenOrdersAsync(CancellationToken ct)
        {
            IReadOnlyList<ChildOrderSnapshot> open = _state.Orders
                .Where(x => x.Status != SharedOrderStatus.Filled && x.Status != SharedOrderStatus.Canceled)
                .Select(ToSnapshot)
                .ToList();
            return Task.FromResult(open);
        }

        public Task<bool> CancelOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var order = _state.Orders.FirstOrDefault(x => x.OrderId == orderId);
            if (order == null)
                return Task.FromResult(false);

            order.Status = SharedOrderStatus.Canceled;
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<SharedPosition>> GetPositionsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<SharedPosition>>(_state.PositionsFor(_accountId).ToList());

        public Task<HttpResult<string>> SetPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, decimal triggerPrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            _state.SetPositionTpSlCallCount++;
            if (_state.NextTpSlSetShouldFail)
            {
                _state.NextTpSlSetShouldFail = false;
                return Task.FromResult(Failure(ArgumentError.Invalid("TpSl", "Simulated TP/SL failure")));
            }

            var position = FindOrCreatePosition(baseAsset, quoteAsset, positionSide);
            if (isTakeProfit)
                position.TakeProfitPrice = triggerPrice;
            else
                position.StopLossPrice = triggerPrice;

            return Task.FromResult(Success(string.Empty)); // mirrors Bybit's real adapter, which returns an empty SharedId (no separate order)
        }

        public bool SupportsNativeTrailingStop => _state.SupportsNativeTrailingStop;

        public Task<HttpResult<string>> SetNativeTrailingStopAsync(string baseAsset, string quoteAsset, decimal? trailingDistance, decimal? activePrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            _state.SetNativeTrailingStopCallCount++;
            _state.NativeTrailingStopCalls.Add((baseAsset, quoteAsset, trailingDistance, activePrice));
            if (_state.NextNativeTrailingStopShouldFail)
            {
                _state.NextNativeTrailingStopShouldFail = false;
                return Task.FromResult(Failure(ArgumentError.Invalid("TrailingStop", "Simulated native trailing-stop failure")));
            }

            return Task.FromResult(Success(string.Empty));
        }

        public Task<bool> CancelPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct)
        {
            _state.CancelPositionTpSlCallCount++;
            if (_state.NextCancelTpSlShouldFail)
            {
                _state.NextCancelTpSlShouldFail = false;
                return Task.FromResult(false);
            }

            var position = _state.PositionsFor(_accountId).FirstOrDefault(x => x.Symbol == $"{baseAsset}{quoteAsset}" && x.PositionSide == positionSide);
            if (position == null)
                return Task.FromResult(true); // nothing open to cancel - treat as already-cleared success

            if (isTakeProfit)
                position.TakeProfitPrice = null;
            else
                position.StopLossPrice = null;

            return Task.FromResult(true);
        }

        public Task<SharedPositionMode> GetPositionModeAsync(string baseAsset, string quoteAsset, CancellationToken ct)
            => Task.FromResult(_state.PositionMode);

        public Task<IReadOnlyDictionary<(string Symbol, SharedPositionSide Side), SharedMarginMode>> GetPositionMarginModesAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyDictionary<(string, SharedPositionSide), SharedMarginMode>>(new Dictionary<(string, SharedPositionSide), SharedMarginMode>());

        public Task<decimal?> GetLastPriceAsync(string baseAsset, string quoteAsset, CancellationToken ct)
            => Task.FromResult(_state.LastPrice);

        public Task<IReadOnlyDictionary<string, decimal>> GetLastPricesAsync(IReadOnlyList<(string BaseAsset, string QuoteAsset)> symbols, CancellationToken ct)
        {
            var wanted = symbols.Select(x => $"{x.BaseAsset}{x.QuoteAsset}").ToHashSet(StringComparer.OrdinalIgnoreCase);
            IReadOnlyDictionary<string, decimal> result = _state.PricesBySymbol
                .Where(kv => wanted.Contains(kv.Key))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            return Task.FromResult(result);
        }

        public Task<decimal?> GetTotalEquityAsync(CancellationToken ct)
            => Task.FromResult(_state.EquityByAccountId.TryGetValue(_accountId, out var equity) ? equity : null);

        public Task<ChildAccountBalanceSummary?> GetAccountBalanceSummaryAsync(CancellationToken ct)
            => Task.FromResult(_state.BalanceSummaryByAccountId.TryGetValue(_accountId, out var summary) ? summary : null);

        public Task<(IReadOnlyList<ClosedPnlEntry>? Items, string? NextCursor)> GetClosedPnlAsync(DateTime startTime, DateTime endTime, string? cursor, CancellationToken ct)
        {
            _state.ClosedPnlStartTimeCallLog.Add(startTime);

            if (!_state.ClosedPnlByAccountId.TryGetValue(_accountId, out var entries))
                return Task.FromResult<(IReadOnlyList<ClosedPnlEntry>?, string?)>((null, null));

            IReadOnlyList<ClosedPnlEntry> filtered = entries.Where(x => x.CloseTime >= startTime && x.CloseTime <= endTime).ToList();
            return Task.FromResult<(IReadOnlyList<ClosedPnlEntry>?, string?)>((filtered, null));
        }

        public Task<bool> TrySetHedgeModeAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            // Mirrors Bybit's real restriction: switching position mode fails outright while the symbol has
            // any open position, on either side.
            var symbol = $"{baseAsset}{quoteAsset}";
            var hasOpenPosition = _state.PositionsFor(_accountId).Any(x => x.Symbol == symbol && x.PositionSize != 0);
            if (hasOpenPosition)
                return Task.FromResult(false);

            _state.PositionMode = SharedPositionMode.HedgeMode; // global for simplicity - see FakeExchangeState.PositionMode
            return Task.FromResult(true);
        }

        public Task<decimal?> GetMaxMarketOrderQuantityAsync(string baseAsset, string quoteAsset, CancellationToken ct)
            => Task.FromResult(_state.MaxMarketOrderQuantity);

        public Task<HttpResult<decimal>> SetLeverageAsync(string baseAsset, string quoteAsset, decimal leverage, SharedPositionSide? positionSide, CancellationToken ct)
        {
            _state.SetLeverageCalls.Add((_accountId, baseAsset, quoteAsset, leverage, positionSide));
            if (_state.NextSetLeverageShouldFail)
            {
                _state.NextSetLeverageShouldFail = false;
                return Task.FromResult(new HttpResult<decimal>("Fake", default, ArgumentError.Invalid("Leverage", "Simulated leverage failure")));
            }

            if (positionSide != null)
                FindOrCreatePosition(baseAsset, quoteAsset, positionSide.Value).Leverage = leverage;

            return Task.FromResult(new HttpResult<decimal>("Fake", leverage, null));
        }

        private SharedPosition FindOrCreatePosition(string baseAsset, string quoteAsset, SharedPositionSide positionSide)
        {
            var symbol = $"{baseAsset}{quoteAsset}";
            var positions = _state.PositionsFor(_accountId);
            var existing = positions.FirstOrDefault(x => x.Symbol == symbol && x.PositionSide == positionSide);
            if (existing != null)
                return existing;

            var created = new SharedPosition(new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset), symbol, 1m, DateTime.UtcNow) { PositionSide = positionSide };
            positions.Add(created);
            return created;
        }

        private static ChildOrderSnapshot ToSnapshot(FakeOrder order) => new(order.OrderId, order.ClientOrderId, order.Status, order.AveragePrice,
            order.Status == SharedOrderStatus.Filled ? order.Quantity : null, order.Type, order.Price, order.Quantity,
            new SharedSymbol(TradingMode.PerpetualLinear, order.BaseAsset, order.QuoteAsset));

        private static HttpResult<string> Success(string orderId) =>
            new HttpResult<string>("Fake", orderId, null);

        private static HttpResult<string> Failure(Error error) => new HttpResult<string>("Fake", null, error);
    }

    public class FakeChildTradingClientFactory : IChildTradingClientFactory
    {
        private readonly FakeExchangeState _state;

        public FakeChildTradingClientFactory(FakeExchangeState state)
        {
            _state = state;
        }

        public IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode, bool applySymbolMapping = false) => new FakeChildTradingClient(_state, childAccount.Id);
    }
}
