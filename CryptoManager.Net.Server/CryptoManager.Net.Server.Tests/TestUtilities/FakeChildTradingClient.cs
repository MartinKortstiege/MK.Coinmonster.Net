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
        public decimal Quantity { get; init; }
        public SharedOrderStatus Status { get; set; }
        public decimal? AveragePrice { get; set; }
    }

    /// <summary>
    /// Shared state, deliberately outlives any single FakeChildTradingClientFactory instance — lets tests
    /// simulate a process restart by constructing a *second* factory/executor set against the same state.
    /// </summary>
    public class FakeExchangeState
    {
        public List<SymbolRules> Rules { get; } = new();
        public List<FakeOrder> Orders { get; } = new();
        public bool AutoFill { get; set; } = true;
        public bool NextPlaceShouldFail { get; set; }
        public int GetAllSymbolRulesCallCount;

        private int _nextOrderId = 1;
        public string NextOrderId() => (_nextOrderId++).ToString();
    }

    public class FakeChildTradingClient : IChildTradingClient
    {
        private readonly FakeExchangeState _state;

        public FakeChildTradingClient(FakeExchangeState state)
        {
            _state = state;
        }

        public Task<IReadOnlyList<SymbolRules>> GetAllSymbolRulesAsync(CancellationToken ct)
        {
            _state.GetAllSymbolRulesCallCount++;
            return Task.FromResult<IReadOnlyList<SymbolRules>>(_state.Rules.ToList());
        }

        public Task<ExchangeWebResult<string>> PlaceMarketOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, string clientOrderId, decimal? referencePrice, CancellationToken ct)
        {
            if (_state.NextPlaceShouldFail)
            {
                _state.NextPlaceShouldFail = false;
                return Task.FromResult(Failure(ArgumentError.Invalid("Balance", "Simulated insufficient balance")));
            }

            var order = new FakeOrder
            {
                OrderId = _state.NextOrderId(),
                ClientOrderId = clientOrderId,
                BaseAsset = baseAsset,
                QuoteAsset = quoteAsset,
                Side = side,
                Quantity = quantity,
                Status = _state.AutoFill ? SharedOrderStatus.Filled : SharedOrderStatus.Open,
                AveragePrice = _state.AutoFill ? (referencePrice ?? 0m) : null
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

        public Task<bool> CancelOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var order = _state.Orders.FirstOrDefault(x => x.OrderId == orderId);
            if (order == null)
                return Task.FromResult(false);

            order.Status = SharedOrderStatus.Canceled;
            return Task.FromResult(true);
        }

        private static ChildOrderSnapshot ToSnapshot(FakeOrder order) => new(order.OrderId, order.ClientOrderId, order.Status, order.AveragePrice, order.Status == SharedOrderStatus.Filled ? order.Quantity : null);

        private static ExchangeWebResult<string> Success(string orderId) =>
            new ExchangeWebResult<string>("Fake", null, null, null, null, null, null, null, null, null, null, null, null, ResultDataSource.Server, orderId, null);

        private static ExchangeWebResult<string> Failure(Error error) => new ExchangeWebResult<string>("Fake", error);
    }

    public class FakeChildTradingClientFactory : IChildTradingClientFactory
    {
        private readonly FakeExchangeState _state;

        public FakeChildTradingClientFactory(FakeExchangeState state)
        {
            _state = state;
        }

        public IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode) => new FakeChildTradingClient(_state);
    }
}
