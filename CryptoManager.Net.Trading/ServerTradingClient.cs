using CryptoManager.Net.Trading.Abstractions;
using CryptoManager.Net.Trading.Models;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CryptoManager.Net.Trading;

/// <summary>
/// ServerAccount-mode ITradingClient - a thin HTTP client against the CryptoManager.Net server's
/// OrdersController/BalancesController, trading through one of the user's server-side configured
/// UserApiKeys (<see cref="ApiKeyId"/>). Auth (Bearer + refresh-on-401) is handled entirely by
/// JwtAuthDelegatingHandler on the injected HttpClient - this class does no token handling itself, same
/// separation of concerns CryptoManager.Net.UI's RestService classes have (there via AuthStateProvider
/// instead, since that host is WASM-only).
///
/// <see cref="SupportsFuturesOrders"/> is always false: PlaceOrderAsync on the server only ever calls
/// PlaceSpotOrderAsync (see OrdersController.cs) - FuturesController exists but only manages EXISTING
/// positions (close/set-tpsl/trailing-tp), there is no server endpoint to open a new leveraged position.
/// Opening real Futures positions server-side would need a new endpoint - out of scope for this pass (see
/// doc/Architeture/CoinMonsterMaui-Trading-Modes.md).
/// </summary>
public class ServerTradingClient : ITradingClient
{
    private static readonly JsonSerializerOptions JsonOptions = BuildJsonOptions();

    private readonly HttpClient _httpClient;
    private readonly int _apiKeyId;

    public ServerTradingClient(HttpClient httpClient, int apiKeyId)
    {
        _httpClient = httpClient;
        _apiKeyId = apiKeyId;
    }

    public bool SupportsFuturesOrders => false;

    public Task<TradingResult> PlaceFuturesOrderAsync(TradingFuturesOrderRequest request, CancellationToken ct = default)
        => Task.FromResult(TradingResult.Fail(
            "Der Server unterstützt aktuell nur Spot-Orders - eine neue Futures-Position lässt sich darüber " +
            "noch nicht eröffnen (siehe doc/Architeture/CoinMonsterMaui-Trading-Modes.md). Für gehebelte Trades " +
            "aktuell den Standalone-Modus (direkte Börsenverbindung) verwenden.",
            "FuturesNotSupportedByServer"));

    public async Task<TradingResult> PlaceSpotOrderAsync(TradingSpotOrderRequest request, CancellationToken ct = default)
    {
        if (!request.IsMarketOrder && request.LimitPrice == null)
            return TradingResult.Fail("LimitPrice ist für eine Limit-Order erforderlich.");

        var body = new
        {
            ApiKeyId = _apiKeyId,
            request.SymbolId,
            // Sent as plain strings, matching SharedOrderSide/SharedOrderType's member names exactly (the
            // server's [FromBody] model binder uses JsonStringEnumConverter, see Program.cs) - this project
            // deliberately has no CryptoExchange.Net dependency of its own for this call, only
            // DirectExchangeTradingClient needs the real SharedApis types.
            OrderSide = request.Side == TradingOrderSide.Buy ? "Buy" : "Sell",
            OrderType = request.IsMarketOrder ? "Market" : "Limit",
            request.LimitPrice,
            request.BaseQuantity,
            request.QuoteQuantity
        };

        try
        {
            var response = await _httpClient.PostAsJsonAsync("orders", body, JsonOptions, ct);
            var result = await ReadAsync<object>(response, ct);
            return result.Success ? TradingResult.Ok() : TradingResult.FromError(result.Error!);
        }
        catch (Exception ex)
        {
            return TradingResult.Fail(ex.Message, "NetworkError");
        }
    }

    public async Task<TradingResult<IReadOnlyList<TradingBalance>>> GetBalancesAsync(CancellationToken ct = default)
    {
        try
        {
            var response = await _httpClient.GetAsync($"balances/exchange?apiKeyId={_apiKeyId}&pageSize=200", ct);
            if (!response.IsSuccessStatusCode)
                return TradingResult<IReadOnlyList<TradingBalance>>.Fail($"HTTP {(int)response.StatusCode}");

            var result = await response.Content.ReadFromJsonAsync<ServerApiResultPaged<IEnumerable<ServerBalance>>>(JsonOptions, ct);
            if (result == null)
                return TradingResult<IReadOnlyList<TradingBalance>>.Fail("Leere Antwort vom Server");
            if (!result.Success)
            {
                var error = result.Errors.FirstOrDefault();
                return TradingResult<IReadOnlyList<TradingBalance>>.Fail(error?.Message ?? "Unbekannter Fehler", error?.Code);
            }

            IReadOnlyList<TradingBalance> balances = (result.Data ?? []).Select(x => new TradingBalance(x.Asset, x.Available ?? x.Total, x.Total)).ToList();
            return TradingResult<IReadOnlyList<TradingBalance>>.Ok(balances);
        }
        catch (Exception ex)
        {
            return TradingResult<IReadOnlyList<TradingBalance>>.Fail(ex.Message, "NetworkError");
        }
    }

    private static async Task<TradingResult> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        ServerApiResult? data = null;
        try
        {
            data = await response.Content.ReadFromJsonAsync<ServerApiResult>(JsonOptions, ct);
        }
        catch
        {
            // Fall through to the HTTP-status-based error below - a non-JSON body (e.g. a raw 401/500 page)
            // is still reported, just without the server's own error text.
        }

        if (data == null)
            return response.IsSuccessStatusCode ? TradingResult.Ok() : TradingResult.Fail($"HTTP {(int)response.StatusCode}");

        if (!data.Success)
        {
            var error = data.Errors.FirstOrDefault();
            return TradingResult.Fail(error?.Message ?? "Unbekannter Fehler", error?.Code);
        }

        return TradingResult.Ok();
    }

    private static JsonSerializerOptions BuildJsonOptions()
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    /// <summary>Trimmed mirror of CryptoManager.Net.UI's ApiBalance (Models/ApiModels/Response/ApiBalance.cs)
    /// - only the fields GetBalancesAsync actually needs.</summary>
    private class ServerBalance
    {
        public string Asset { get; set; } = string.Empty;
        public decimal? Available { get; set; }
        public decimal Total { get; set; }
    }
}
