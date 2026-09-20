namespace CryptoManager.Net.Trading.Abstractions;

/// <summary>
/// Analog to CryptoManager.Net.Charts.Abstractions.IChartDataProvider - the one seam between the shared
/// Order-Panel UI (CryptoManager.Net.Charts/Components/OrderPanel.razor) and however orders actually get
/// placed. Lives in its own tiny assembly (no CryptoClients.Net/CryptoExchange.Net dependency) so Charts -
/// shared with the WASM-hosted CryptoManager.Net.UI - can reference it without pulling exchange-SDK weight
/// into a browser bundle that may not even use trading. The two real implementations
/// (DirectExchangeTradingClient for Standalone mode, ServerTradingClient for ServerAccount mode) live in the
/// separate CryptoManager.Net.Trading project, referenced only by CoinMonsterMaui.Net - see
/// doc/Architeture/CoinMonsterMaui-Trading-Modes.md for the full architecture rationale. A host that has no
/// ITradingClient to offer (CryptoManager.Net.UI, CryptoSeeker.Net today) simply doesn't pass one to
/// TradingChartPage/OrderPanel - both treat it as an optional parameter and show an explanatory
/// "not available" state instead of a submit button.
/// </summary>
public interface ITradingClient
{
    /// <summary>
    /// False for ServerTradingClient: CryptoManager.Net's OrdersController only ever places Spot orders -
    /// FuturesController exists but only manages EXISTING positions (close/TP-SL/trailing-tp), there is no
    /// server endpoint to open a brand new leveraged position. True for DirectExchangeTradingClient, which
    /// places futures orders straight against the exchange and doesn't need such a server endpoint at all.
    /// OrderPanel checks this before enabling its Submit button (it's inherently a leveraged/futures-style
    /// order ticket) rather than silently no-op'ing or mis-routing a leveraged order through the Spot path.
    /// </summary>
    bool SupportsFuturesOrders { get; }

    Task<TradingResult> PlaceSpotOrderAsync(TradingSpotOrderRequest request, CancellationToken ct = default);

    Task<TradingResult> PlaceFuturesOrderAsync(TradingFuturesOrderRequest request, CancellationToken ct = default);

    Task<TradingResult<IReadOnlyList<TradingBalance>>> GetBalancesAsync(CancellationToken ct = default);
}
