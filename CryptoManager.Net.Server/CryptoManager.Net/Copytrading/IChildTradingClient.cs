using CryptoClients.Net.Models;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Copytrading
{
    public record SymbolRules(string BaseAsset, string QuoteAsset, bool Trading, decimal? MinTradeQuantity, decimal? MinNotionalValue, decimal? QuantityStep, int? QuantityDecimals, decimal? PriceStep = null, int? PriceDecimals = null);

    /// <summary>Account-level totals from a single Unified Trading Account wallet-balance call - see
    /// GetAccountBalanceSummaryAsync. All USD-denominated, per Bybit's own account-overview semantics.</summary>
    public record ChildAccountBalanceSummary(decimal? Equity, decimal? WalletBalance, decimal? AvailableMargin, decimal? UnrealizedPnl);

    /// <summary>One closed position from Bybit's own Closed PnL history - see GetClosedPnlAsync. Already
    /// fully aggregated by the exchange (avg entry/exit price, total realized PnL) - no FIFO fill-matching
    /// needed, unlike MasterTradeTracker's event-driven approach. Leverage is what ROI% (FuturesController)
    /// divides notional by to get margin - null means "unknown", callers fall back to notional-only (today's
    /// pre-fix behavior). Bybit/Bitunix both return real per-trade leverage directly; Bitget's closed-position
    /// history has no leverage field at all (confirmed live, 2026-08-08) - its branch instead fetches the
    /// CURRENT per-symbol leverage setting as a best-effort approximation, which can be wrong if leverage was
    /// changed after the trade closed (see that branch's own comment for why no better source exists).</summary>
    // No OpenTime field - confirmed live that neither Bybit's nor Bitunix's closed-position/closed-pnl
    // endpoints expose a genuine position-open timestamp (only the closing record's own create/update times,
    // which are both effectively the close moment) - a field here would just invite re-introducing the
    // "Open Time == Close Time" bug rather than being useful.
    public record ClosedPnlEntry(string ExchangeOrderId, string Symbol, SharedOrderSide Side, decimal Qty, decimal EntryPrice, decimal ExitPrice, decimal RealizedPnl, decimal? OpenFee, decimal? CloseFee, DateTime CloseTime, decimal? Leverage = null);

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
        /// positionSide must be null for a OneWay-mode account/symbol (the exchange infers the position from
        /// side/reduceOnly alone) and the actual Long/Short position side for a Hedge-mode one (where Long
        /// and Short are independent, simultaneous positions and the exchange needs to be told which one
        /// this order targets) - see GetPositionModeAsync. Passing a non-null value against a OneWay
        /// account/symbol (or vice versa) is rejected by the exchange (confirmed: Bybit errors "position idx
        /// not match position mode").
        /// slippageTolerancePct is Bybit-specific (see SdkChildTradingClient's doc comment on the native
        /// bypass this uses) - null uses the default (5%); only ever overridden for a user-triggered manual
        /// sync retry after an explicit "order price outside the allowed band" rejection (Bybit 30208/30209).
        /// Ignored entirely for Spot and for any non-Bybit exchange.
        /// </summary>
        Task<HttpResult<string>> PlaceMarketOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, string clientOrderId, decimal? referencePrice, bool reduceOnly, SharedPositionSide? positionSide, CancellationToken ct, decimal? slippageTolerancePct = null);

        /// <summary>
        /// Places a Limit entry order (Prompt 2.4 — mirrors a still-open Master Limit entry order onto the
        /// Child before it fills). Futures only; not called for Spot links. See PlaceMarketOrderAsync's doc
        /// comment for positionSide's OneWay-vs-Hedge contract.
        /// </summary>
        Task<HttpResult<string>> PlaceLimitOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, decimal price, string clientOrderId, SharedPositionSide? positionSide, CancellationToken ct);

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
        /// this symbol/side — a position-level attribute (e.g. Bybit's Full-mode trading-stop), not a
        /// separate order, via CryptoExchange.Net.SharedApis.IFuturesTpSlRestClient. The returned string is
        /// whatever SharedId the exchange adapter reports (empty for Bybit specifically — its trading-stop
        /// endpoint doesn't return an order id, there being no separate order). Not meaningful for Spot (no
        /// position TP/SL concept in this codebase — Spot TP/SL, where it exists, is a separate trigger
        /// order, a different mechanism this does not cover); callers must not invoke this for Spot links.
        /// positionMode/positionSide identify exactly which position (Hedge: Long or Short independently: OneWay:
        /// the account's single position, side is still required by the shared request type but is ignored
        /// by the exchange when positionMode is OneWay) this applies to - see GetPositionModeAsync.
        /// </summary>
        Task<HttpResult<string>> SetPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, decimal triggerPrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct);

        /// <summary>Clears an active Take Profit or Stop Loss on the account's open Futures position for this symbol/side. See SetPositionTpSlAsync for positionMode/positionSide.</summary>
        Task<bool> CancelPositionTpSlAsync(string baseAsset, string quoteAsset, bool isTakeProfit, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct);

        /// <summary>
        /// True when this account/exchange has a genuine, exchange-managed Trailing Stop position attribute
        /// (Bybit Linear Futures: activePrice + trailingStop, set atomically via SetNativeTrailingStopAsync,
        /// tracked continuously by the exchange itself) - false means the caller must fall back to an
        /// app-side polling emulation instead (see FuturesTrailingTpService). Only Bybit currently; Bitget
        /// has no equivalent position attribute (only separate trigger-order types), Bitunix has none at all.
        /// </summary>
        bool SupportsNativeTrailingStop { get; }

        /// <summary>
        /// Sets (both non-null) or clears (both null) a native exchange-managed trailing stop on the
        /// position - only call when SupportsNativeTrailingStop is true. trailingDistance is an ABSOLUTE
        /// price distance (not a percentage - the exchange's own native unit, e.g. Bybit's trailingStop),
        /// activePrice is the price the exchange only starts tracking from (before that, nothing happens at
        /// all). Unlike SetPositionTpSlAsync, this is tracked and moved by the exchange itself going forward
        /// - no repeated calls needed.
        /// </summary>
        Task<HttpResult<string>> SetNativeTrailingStopAsync(string baseAsset, string quoteAsset, decimal? trailingDistance, decimal? activePrice, SharedPositionMode positionMode, SharedPositionSide positionSide, CancellationToken ct);

        /// <summary>
        /// The account's configured position mode for this symbol (Bybit: configurable per symbol, not just
        /// per account - SharedPositionModeSelection.PerSymbol). Needed before placing a brand-new entry
        /// order, where there's no existing live SharedPosition.PositionMode to read yet (every other caller
        /// that already has a live position in hand should prefer that field over calling this again).
        /// </summary>
        Task<SharedPositionMode> GetPositionModeAsync(string baseAsset, string quoteAsset, CancellationToken ct);

        /// <summary>
        /// Cross/Isolated margin mode per (symbol, side) for every currently open Futures position on this
        /// account - always empty for Spot. Unlike every other member here, this is NOT exchange-agnostic:
        /// CryptoExchange.Net.SharedApis' SharedPosition (see GetPositionsAsync) has no margin-mode field at
        /// all, and the shared GetPositionsAsync call silently drops Bybit's own TradeMode value while
        /// mapping into it - there is no shared-API way to get this. Implementations are expected to bypass
        /// the shared wrapper and call the exchange's native API directly for this one piece of data (this
        /// project is Bybit-only in practice already - see the SettleAsset/PositionIdx handling elsewhere -
        /// so a Bybit-specific implementation is acceptable here rather than leaving this unimplementable).
        /// Used only for display (the positions dashboard) - never for order placement/sizing decisions.
        /// </summary>
        Task<IReadOnlyDictionary<(string Symbol, SharedPositionSide Side), SharedMarginMode>> GetPositionMarginModesAsync(CancellationToken ct);

        /// <summary>
        /// A fresh current market price for this symbol (Futures: LastPrice, falling back to MarkPrice; Spot:
        /// LastPrice) - null if the ticker call fails. Meant as the reference price for PlaceMarketOrderAsync
        /// when no better one is available (e.g. a manual sync, where the Master's position AverageOpenPrice
        /// can be stale by days/weeks - confirmed live: Bybit rejected/never-filled orders using that stale
        /// cost-basis price as the simulated-Market reference). Prefer an actually-fresh price you already
        /// have (e.g. a just-filled MasterEvent.Price) over calling this when one's available.
        /// </summary>
        Task<decimal?> GetLastPriceAsync(string baseAsset, string quoteAsset, CancellationToken ct);

        /// <summary>
        /// Fresh current market prices for several symbols at once, keyed by the exchange's raw Symbol string
        /// (e.g. "BTCUSDT") - one bulk ticker call, NOT one GetLastPriceAsync call per symbol. Backs
        /// FuturesController.GetPricesAsync's ~1s-polled "Price" column, where a plain Futures account can
        /// have many open positions and per-symbol REST calls every second would not scale. A symbol missing
        /// from the result means its price could not be determined (same "unknown" contract as
        /// GetLastPriceAsync returning null) - callers must not assume every requested symbol comes back.
        /// </summary>
        Task<IReadOnlyDictionary<string, decimal>> GetLastPricesAsync(IReadOnlyList<(string BaseAsset, string QuoteAsset)> symbols, CancellationToken ct);

        /// <summary>
        /// Best-effort switch to Hedge mode for this symbol - returns false (and leaves the account exactly
        /// as it was) rather than throwing if the exchange refuses, which is expected and common: Bybit
        /// rejects a position-mode switch outright while the symbol has any open position or active order,
        /// regardless of side. Safe to call unconditionally when already in Hedge mode (a no-op success).
        /// Callers must re-check/assume Hedge only after this returns true - a false result means the
        /// account is still whatever mode GetPositionModeAsync last reported.
        /// </summary>
        Task<bool> TrySetHedgeModeAsync(string baseAsset, string quoteAsset, CancellationToken ct);

        /// <summary>
        /// The exchange's maximum quantity for a single Market order on this symbol - null if unknown/not
        /// enforced (e.g. non-Bybit, or the lookup itself fails; callers should then place a single order as
        /// before, not assume no limit exists in a way that silently drops data). Reported live: a manual
        /// sync needing 13,005 MASK (Master position * a 5x Factor) was rejected outright by Bybit
        /// ("exceeds maximum limit allowed", error 10001) because a single Market order on that symbol is
        /// capped well below that - SyncChildToMasterAsync uses this to split an oversized delta into
        /// several sequential orders instead of failing the whole sync.
        /// </summary>
        Task<decimal?> GetMaxMarketOrderQuantityAsync(string baseAsset, string quoteAsset, CancellationToken ct);

        /// <summary>
        /// Total account equity in USD (Bybit: Unified Trading Account wallet balance) - null if unknown
        /// (non-Bybit account, or the call failed). Used by EquityGuardService for its percentage-of-equity
        /// loss threshold; nowhere else reads this today.
        /// </summary>
        Task<decimal?> GetTotalEquityAsync(CancellationToken ct);

        /// <summary>
        /// Same underlying Bybit call as GetTotalEquityAsync, exposing the rest of that response's
        /// account-level totals (Wallet Balance, Available Margin, account-wide Unrealized P&amp;L) - used by
        /// the Copytrading child dashboard. Null for a non-Bybit account or if the call fails, same
        /// "can't evaluate right now" contract as GetTotalEquityAsync.
        /// </summary>
        Task<ChildAccountBalanceSummary?> GetAccountBalanceSummaryAsync(CancellationToken ct);

        /// <summary>
        /// Bybit-native call to the Closed PnL history endpoint (/v5/position/closed-pnl) - used by
        /// FuturesTradeSyncService to catch up a plain (non-Copytrading) account's own trade history
        /// on-demand. Unlike every other member here, this is account-wide, not per-symbol - the caller
        /// doesn't know in advance which symbols this account has traded, so the exchange's own "all
        /// symbols" mode (no symbol filter) is used. Cursor-paginated: pass the previous call's NextCursor
        /// to continue; null NextCursor means no more pages. Null Items (not an empty list) on
        /// failure/non-Bybit account - callers must treat that as "couldn't sync right now", not "no trades".
        /// startTime and endTime are both required and the interval between them must not exceed 7 days -
        /// confirmed live: Bybit silently ignores a lone startTime with no endTime and falls back to its own
        /// default (the last 7 days), so a caller wanting older history MUST loop in &lt;=7-day windows
        /// itself (see FuturesTradeSyncService.SyncAsync) rather than passing one wide startTime.
        /// </summary>
        Task<(IReadOnlyList<ClosedPnlEntry>? Items, string? NextCursor)> GetClosedPnlAsync(DateTime startTime, DateTime endTime, string? cursor, CancellationToken ct);

        /// <summary>
        /// Sets this Child's leverage for a symbol before entering/enlarging a Futures position
        /// (CopyTradeExecutor.TryApplyMaxLeverageAsync) - best-effort by design: the caller logs a failure and
        /// still places the entry rather than blocking it, since most exchanges reject a leverage change while
        /// a position is already open on that side (a followup buildout onto an existing position is expected
        /// to hit exactly this and no-op - the leverage set on the position's first entry is still correct and
        /// stays in effect). positionSide mirrors PlaceMarketOrderAsync's own contract (null for OneWay, the
        /// actual Long/Short side for Hedge) - not meaningful for Spot, never called for a Spot link.
        /// </summary>
        Task<HttpResult<decimal>> SetLeverageAsync(string baseAsset, string quoteAsset, decimal leverage, SharedPositionSide? positionSide, CancellationToken ct);
    }

    public interface IChildTradingClientFactory
    {
        /// <summary>
        /// applySymbolMapping wraps the result in a CopySymbolMapping-aware translating decorator when true -
        /// ONLY set this for a genuine Child-role resolution (the account whose native asset names may differ
        /// from the Master's). Defaults to false so every existing call - including every Master-role
        /// resolution, which must never be translated since the Master's own names ARE the reference the
        /// mapping translates against - keeps behaving exactly as before without needing to change. childAccount
        /// is used for both roles historically (see call sites) despite the parameter name; nothing here
        /// infers role from it, the caller must say so explicitly.
        /// </summary>
        IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode, bool applySymbolMapping = false);
    }
}
