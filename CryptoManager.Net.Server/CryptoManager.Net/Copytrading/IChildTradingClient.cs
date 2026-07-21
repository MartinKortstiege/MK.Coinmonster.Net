using CryptoClients.Net.Models;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Copytrading
{
    public record SymbolRules(string BaseAsset, string QuoteAsset, bool Trading, decimal? MinTradeQuantity, decimal? MinNotionalValue, decimal? QuantityStep, int? QuantityDecimals);

    public record ChildOrderSnapshot(string OrderId, string? ClientOrderId, SharedOrderStatus Status, decimal? AveragePrice, decimal? QuantityFilled);

    /// <summary>
    /// Seam between CopyEngine and the Child account's real exchange client — narrow and project-owned
    /// (not the raw IExchangeRestClient, a huge multi-exchange SDK surface not worth faking in full) so
    /// tests can fake order execution with a handful of members, mirroring IMasterEventSource's design in US-3.
    /// Uses (baseAsset, quoteAsset) everywhere instead of a raw symbol string, mirroring SharedSymbol — lets
    /// each exchange's SDK client resolve its own native symbol format internally.
    /// </summary>
    public interface IChildTradingClient
    {
        Task<IReadOnlyList<SymbolRules>> GetAllSymbolRulesAsync(CancellationToken ct);

        /// <summary>referencePrice is only used if the exchange requires a price even for Market orders (to compute simulated slippage) — pass the MasterEvent's price as the best available reference.</summary>
        Task<ExchangeWebResult<string>> PlaceMarketOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, string clientOrderId, decimal? referencePrice, CancellationToken ct);

        Task<ChildOrderSnapshot?> GetOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct);

        /// <summary>All open orders for the pair — callers filter by ClientOrderId themselves; GetOpenOrdersRequest has no such filter parameter.</summary>
        Task<IReadOnlyList<ChildOrderSnapshot>> GetOpenOrdersAsync(string baseAsset, string quoteAsset, CancellationToken ct);

        Task<bool> CancelOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct);
    }

    public interface IChildTradingClientFactory
    {
        IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode);
    }
}
