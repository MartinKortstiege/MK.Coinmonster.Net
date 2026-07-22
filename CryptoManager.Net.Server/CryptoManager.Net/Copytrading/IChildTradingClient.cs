using CryptoClients.Net.Models;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Copytrading
{
    public record SymbolRules(string BaseAsset, string QuoteAsset, bool Trading, decimal? MinTradeQuantity, decimal? MinNotionalValue, decimal? QuantityStep, int? QuantityDecimals);

    /// <summary>Price/Quantity are the order's original target values (not the filled amount — see QuantityFilled/AveragePrice for that); SharedSymbol is populated so callers can recover BaseAsset/QuoteAsset without already knowing the symbol (needed by PositionReconciliationService's open-order safety net, which discovers orders via GetAllOpenOrdersAsync rather than a known symbol).</summary>
    public record ChildOrderSnapshot(string OrderId, string? ClientOrderId, SharedOrderStatus Status, decimal? AveragePrice, decimal? QuantityFilled, SharedOrderType Type, decimal? Price, decimal Quantity, SharedSymbol? SharedSymbol);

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

        /// <summary>
        /// referencePrice is only used if the exchange requires a price even for Market orders (to compute
        /// simulated slippage) — pass the MasterEvent's price as the best available reference.
        /// reduceOnly must be true for a position-closing order (HandleExitFilledAsync) — without it, a
        /// quantity that's even slightly off from the actual held position (rounding drift, a redelivered
        /// event, anything) doesn't get safely clamped/rejected by the exchange, it flips the position to
        /// the opposite side instead. Ignored for Spot (no leverage/position concept there).
        /// </summary>
        Task<ExchangeWebResult<string>> PlaceMarketOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, string clientOrderId, decimal? referencePrice, bool reduceOnly, CancellationToken ct);

        /// <summary>
        /// Places a Limit entry order (Prompt 2.4 — mirrors a still-open Master Limit entry order onto the
        /// Child before it fills). Futures only; not called for Spot links.
        /// </summary>
        Task<ExchangeWebResult<string>> PlaceLimitOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, decimal price, string clientOrderId, CancellationToken ct);

        Task<ChildOrderSnapshot?> GetOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct);

        /// <summary>All open orders for the pair — callers filter by ClientOrderId themselves; GetOpenOrdersRequest has no such filter parameter.</summary>
        Task<IReadOnlyList<ChildOrderSnapshot>> GetOpenOrdersAsync(string baseAsset, string quoteAsset, CancellationToken ct);

        /// <summary>
        /// All currently open Futures orders across the account, regardless of symbol (always empty for
        /// Spot). Used by PositionReconciliationService's open-order safety net (Prompt 2.4), which doesn't
        /// know a specific symbol up front — mirrors GetPositionsAsync's "whole account, no symbol needed" shape.
        /// </summary>
        Task<IReadOnlyList<ChildOrderSnapshot>> GetAllOpenOrdersAsync(CancellationToken ct);

        Task<bool> CancelOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct);

        /// <summary>
        /// All currently open Futures positions across the account (always empty for Spot — no position
        /// concept there). Exchange-agnostic via CryptoExchange.Net.SharedApis, same as every other member
        /// here. Used by PositionReconciliationService to detect a Master/Child position mismatch
        /// independent of the websocket order-update stream that CopyEngineService normally relies on — this
        /// account can be either a Child or the Master itself (both are just a UserApiKey to this factory).
        /// </summary>
        Task<IReadOnlyList<SharedPosition>> GetPositionsAsync(CancellationToken ct);

        /// <summary>
        /// Sets or moves the Take Profit or Stop Loss on the account's currently open Futures position for
        /// this symbol — a position-level attribute (e.g. Bybit's Full-mode trading-stop), not a separate
        /// order, via CryptoExchange.Net.SharedApis.IFuturesTpSlRestClient. The returned string is whatever
        /// SharedId the exchange adapter reports (empty for Bybit specifically — its trading-stop endpoint
        /// doesn't return an order id, there being no separate order). Not meaningful for Spot (no position
        /// TP/SL concept in this codebase — Spot TP/SL, where it exists, is a separate trigger order, a
        /// different mechanism this does not cover); callers must not invoke this for Spot links.
        /// </summary>
        Task<ExchangeWebResult<string>> SetPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, decimal triggerPrice, CancellationToken ct);

        /// <summary>Clears an active Take Profit or Stop Loss on the account's open Futures position for this symbol.</summary>
        Task<bool> CancelPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, CancellationToken ct);
    }

    public interface IChildTradingClientFactory
    {
        IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode);
    }
}
