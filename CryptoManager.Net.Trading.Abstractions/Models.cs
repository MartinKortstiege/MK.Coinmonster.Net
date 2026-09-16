namespace CryptoManager.Net.Trading.Abstractions;

public enum TradingOrderSide
{
    Buy,
    Sell
}

public record TradingError(string? Code, string Message);

public class TradingResult
{
    public bool Success { get; init; }
    public TradingError? Error { get; init; }

    public static TradingResult Ok() => new() { Success = true };
    public static TradingResult Fail(string message, string? code = null) => new() { Success = false, Error = new TradingError(code, message) };
    public static TradingResult FromError(TradingError error) => new() { Success = false, Error = error };
}

public class TradingResult<T> : TradingResult
{
    public T? Data { get; init; }

    public static TradingResult<T> Ok(T data) => new() { Success = true, Data = data };
    public new static TradingResult<T> Fail(string message, string? code = null) => new() { Success = false, Error = new TradingError(code, message) };
    public new static TradingResult<T> FromError(TradingError error) => new() { Success = false, Error = error };
}

/// <summary>One asset balance, exchange- or server-sourced depending on which ITradingClient is active.</summary>
public record TradingBalance(string Asset, decimal Available, decimal Total);

/// <summary>
/// SymbolId is CryptoManager.Net's composite "EXCHANGE-BASE-QUOTE" id (same convention as
/// CryptoManager.Net.UI's PlaceOrderRequest.SymbolId and CryptoManager.Net.Charts.Abstractions.
/// WatchlistItem.Symbol) - both ITradingClient implementations split it themselves rather than taking
/// Exchange/Base/Quote as separate parameters. IsMarketOrder=false with LimitPrice=null is invalid (an
/// implementation returns a TradingResult.Error for that combination rather than guessing).
/// </summary>
public record TradingSpotOrderRequest(
    string SymbolId,
    TradingOrderSide Side,
    bool IsMarketOrder,
    decimal? LimitPrice,
    decimal? BaseQuantity,
    decimal? QuoteQuantity);

/// <summary>
/// Only a Market-or-Limit, open-a-new-position shape for now (no reduceOnly/positionSide) - this is a brand
/// new position from the app's Order-Panel, not the close/TP-SL management CryptoManager.Net.Server's
/// FuturesController already exposes. See ServerTradingClient's own doc comment for why the server side of
/// this is currently unsupported (SupportsFuturesOrders is false there).
/// </summary>
public record TradingFuturesOrderRequest(
    string SymbolId,
    TradingOrderSide Side,
    decimal Quantity,
    int Leverage,
    decimal? LimitPrice = null);
