using System.Collections.Concurrent;
using CryptoClients.Net;
using CryptoClients.Net.Interfaces;
using CryptoClients.Net.Models;
using CryptoExchange.Net.Authentication;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Trading.Abstractions;

namespace CryptoManager.Net.Trading;

/// <summary>Standalone-mode API credentials for one exchange - see DirectExchangeTradingClient's own doc
/// comment for why these are fetched lazily via a provider delegate rather than held directly.</summary>
public record StandaloneApiCredentials(string Exchange, string Environment, string Key, string Secret, string? Pass);

/// <summary>
/// Standalone-mode ITradingClient - places orders directly against one exchange via CryptoClients.Net's
/// SharedApis surface, the exact same code path CryptoManager.Net.Server itself uses
/// (OrdersController.PlaceOrderAsync for Spot, SdkChildTradingClient.PlaceMarketOrderAsync for Futures) -
/// just called straight from the app with a locally-held API key instead of a server-stored one. No server
/// round-trip, no ApiKeyId.
///
/// The credentials come from <paramref name="credentialsProvider"/>, called fresh on every method rather
/// than read once at construction - SecureStorage (where CoinMonsterMaui.Net keeps the actual secret, see
/// AppConfiguration.ConnectionMode's own doc comment) only exposes an async API, and MauiProgram.
/// CreateMauiApp() itself is synchronous, so the secret can't be resolved eagerly at DI-registration time
/// without blocking startup. Same "read lazily, per call" shape as JwtAuthDelegatingHandler's own
/// IAuthStore.GetJwtAsync in the ServerAccount path.
///
/// Exchange-specific hardening that CryptoManager.Net's Copytrading engine applies (Bybit's native
/// slippage-tolerance bypass for Market orders, Bitget's retry-on-45121 for a transient mark-price
/// rejection - see SdkChildTradingClient.PlaceMarketOrderAsync's own doc comments) is deliberately NOT
/// replicated here, matching how OrdersController itself (the plain client-facing Spot endpoint) doesn't
/// have those special cases either - only Copytrading's own always-on background trading needed them.
/// </summary>
public class DirectExchangeTradingClient(Func<CancellationToken, Task<StandaloneApiCredentials?>> credentialsProvider) : ITradingClient
{
    public bool SupportsFuturesOrders => true;

    public async Task<TradingResult> PlaceSpotOrderAsync(TradingSpotOrderRequest request, CancellationToken ct = default)
    {
        var credentials = await credentialsProvider(ct);
        if (credentials == null)
            return TradingResult.Fail("Kein API-Key für den Standalone-Modus konfiguriert");

        var (exchange, baseAsset, quoteAsset, symbolError) = SplitSymbolId(request.SymbolId, credentials);
        if (symbolError != null)
            return TradingResult.Fail(symbolError);

        var client = BuildClient(credentials, TradingMode.Spot);
        var symbol = new SharedSymbol(TradingMode.Spot, baseAsset, quoteAsset);

        var price = request.LimitPrice;
        var orderClient = client.GetSpotOrderClient(exchange);
        if (price == null && orderClient!.PlaceSpotOrderOptions.RequiredOptionalParameters.Any(x => x.Names.Contains(nameof(PlaceSpotOrderRequest.Price))))
        {
            // Market order on an exchange that still requires a reference price - same fallback
            // OrdersController.PlaceOrderAsync uses (last known price), unavailable here since this client
            // has no DB ticker cache - a caller must pass LimitPrice in that case instead.
            return TradingResult.Fail($"{exchange} benötigt für Market-Orders einen Referenzpreis - bitte LimitPrice mitgeben.");
        }

        var quantity = request.QuoteQuantity is > 0
            ? SharedQuantity.Quote(request.QuoteQuantity.Value)
            : SharedQuantity.Base(request.BaseQuantity!.Value);

        var orderType = request.IsMarketOrder ? SharedOrderType.Market : SharedOrderType.Limit;
        var result = await client.PlaceSpotOrderAsync(exchange,
            new PlaceSpotOrderRequest(symbol, ToSharedSide(request.Side), orderType, quantity, price, timeInForce: null), ct);

        return result.Success ? TradingResult.Ok() : TradingResult.Fail(result.Error!.Message ?? "Unbekannter Fehler", result.Error.ErrorCode?.ToString());
    }

    public async Task<TradingResult> PlaceFuturesOrderAsync(TradingFuturesOrderRequest request, CancellationToken ct = default)
    {
        var credentials = await credentialsProvider(ct);
        if (credentials == null)
            return TradingResult.Fail("Kein API-Key für den Standalone-Modus konfiguriert");

        var (exchange, baseAsset, quoteAsset, symbolError) = SplitSymbolId(request.SymbolId, credentials);
        if (symbolError != null)
            return TradingResult.Fail(symbolError);

        var client = BuildClient(credentials, TradingMode.PerpetualLinear);
        var symbol = new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset);
        var exchangeParameters = BuildFuturesExchangeParameters(exchange);

        // Best-effort, matching SignalTradeExecutor/CopyTradeExecutor's own "a failed SetLeverageAsync call
        // never blocks the entry order" precedent - the position still opens at whatever leverage the
        // exchange already had configured for this symbol if this call fails.
        try
        {
            await client.SetLeverageAsync(exchange, new SetLeverageRequest(symbol, request.Leverage, positionSide: null, exchangeParameters: exchangeParameters), ct);
        }
        catch
        {
            // Ignored - see comment above.
        }

        var futuresOrderClient = client.GetFuturesOrderClient(TradingMode.PerpetualLinear, exchange);
        var price = request.LimitPrice;
        if (price == null && futuresOrderClient != null && futuresOrderClient.PlaceFuturesOrderOptions.RequiredOptionalParameters.Any(x => x.Names.Contains(nameof(PlaceFuturesOrderRequest.Price))))
            return TradingResult.Fail($"{exchange} benötigt für Market-Orders einen Referenzpreis - bitte LimitPrice mitgeben.");

        var orderType = request.LimitPrice == null ? SharedOrderType.Market : SharedOrderType.Limit;
        var placeRequest = new PlaceFuturesOrderRequest(symbol, ToSharedSide(request.Side), orderType, SharedQuantity.Base(request.Quantity), price, reduceOnly: false, clientOrderId: null)
        {
            ExchangeParameters = exchangeParameters
        };

        var result = await client.PlaceFuturesOrderAsync(exchange, placeRequest, ct);
        return result.Success ? TradingResult.Ok() : TradingResult.Fail(result.Error!.Message ?? "Unbekannter Fehler", result.Error.ErrorCode?.ToString());
    }

    public async Task<TradingResult<IReadOnlyList<TradingBalance>>> GetBalancesAsync(CancellationToken ct = default)
    {
        var credentials = await credentialsProvider(ct);
        if (credentials == null)
            return TradingResult<IReadOnlyList<TradingBalance>>.Fail("Kein API-Key für den Standalone-Modus konfiguriert");

        var client = BuildClient(credentials, TradingMode.Spot);
        var balanceClient = client.GetBalancesClient(TradingMode.Spot, credentials.Exchange);
        if (balanceClient == null)
            return TradingResult<IReadOnlyList<TradingBalance>>.Fail($"Balance-Abfrage für {credentials.Exchange} nicht verfügbar");

        var result = await balanceClient.GetBalancesAsync(new GetBalancesRequest(), ct);
        if (!result.Success)
            return TradingResult<IReadOnlyList<TradingBalance>>.Fail(result.Error!.Message ?? "Unbekannter Fehler", result.Error.ErrorCode?.ToString());

        IReadOnlyList<TradingBalance> balances = result.Data.Select(x => new TradingBalance(x.Asset, x.Available, x.Total)).ToList();
        return TradingResult<IReadOnlyList<TradingBalance>>.Ok(balances);
    }

    private static SharedOrderSide ToSharedSide(TradingOrderSide side) => side == TradingOrderSide.Buy ? SharedOrderSide.Buy : SharedOrderSide.Sell;

    private static string NormalizeEnvironment(string environment) => environment.Trim().ToLowerInvariant();

    /// <summary>
    /// One cached <see cref="ExchangeRestClient"/> per (exchange, environment) combo, for the lifetime of the
    /// app process - NOT re-created per call. Confirmed live: constructing a new ExchangeRestClient touches
    /// every exchange SDK CryptoClients.Net bundles (~30 *.Net.dll assemblies - Bitget, Binance, Coinbase,
    /// GateIo, HTX, Kraken, ... - a plain "new ExchangeRestClient(options => {})" with zero exchange-specific
    /// options set was enough to trigger a load attempt for all of them in a throwaway repro), not just the
    /// one exchange actually being used - loading/JIT-ing ~30 assemblies from disk is real, measurable work.
    /// BuildClient used to run this on EVERY GetBalancesAsync/PlaceSpotOrderAsync/PlaceFuturesOrderAsync call
    /// (each constructing its own throwaway ExchangeRestClient), which is exactly what OrderPanel.
    /// RefreshBalance() triggers on opening the Trade panel - reported live as the whole UI freezing at that
    /// exact moment, matching the debug output's burst of "Loaded 'X.Net.dll'" module messages. Reusing one
    /// instance per (exchange, environment) pays that cost once instead of on every trading operation.
    /// </summary>
    private static readonly ConcurrentDictionary<(string Exchange, string Environment), ExchangeRestClient> _clientsByExchangeEnvironment = new();

    private static ExchangeRestClient BuildClient(StandaloneApiCredentials credentials, TradingMode credentialMode)
    {
        // Confirmed root cause of a live NullReferenceException crash (Bitget.Net.4.1.0's
        // BitgetEnvironment.GetEnvironmentByName): every exchange's environment-name lookup in
        // CryptoClients.Net 5.1.0 is a case-sensitive switch matching lowercase "live"/"demo" only - an
        // unmatched name (e.g. the Account page's own "Demo" with a capital D, exactly as typed there)
        // resolves to null via a null-forgiving "!" with no guard, then crashes deep inside the exchange's
        // own REST-API-client constructor the first time it's used (evaluating options.Environment.
        // RestBaseAddress against a null Environment). Every exchange has this same latent hazard, not just
        // Bitget, so this normalizes here rather than only special-casing Bitget.
        var environment = NormalizeEnvironment(credentials.Environment);

        var client = _clientsByExchangeEnvironment.GetOrAdd((credentials.Exchange, environment), key =>
        {
            var environments = new Dictionary<string, string?> { { key.Exchange, key.Environment } };
            return new ExchangeRestClient(options => options.ApiEnvironments = environments);
        });

        // Credentials are cheap to (re-)apply and may have changed since the client was first cached (e.g.
        // the user edited the API key on the Account page) - only the expensive part (constructing the
        // client itself) is what's actually cached above.
        client.SetApiCredentials(ExchangeCredentials.CreateFrom(credentials.Exchange,
            ExchangeCredentials.CreateCredentialsForExchange(credentials.Exchange, new DynamicCredentials(credentialMode, credentials.Key, credentials.Secret, credentials.Pass))));
        return client;
    }

    private static (string Exchange, string BaseAsset, string QuoteAsset, string? Error) SplitSymbolId(string symbolId, StandaloneApiCredentials credentials)
    {
        var parts = symbolId.Split('-');
        if (parts.Length != 3)
            return (string.Empty, string.Empty, string.Empty, $"Ungültiges SymbolId-Format: {symbolId}");

        if (!string.Equals(parts[0], credentials.Exchange, StringComparison.OrdinalIgnoreCase))
            return (string.Empty, string.Empty, string.Empty, $"Symbol {symbolId} gehört nicht zur konfigurierten Börse {credentials.Exchange}");

        return (parts[0], parts[1], parts[2], null);
    }

    // Same per-exchange required-parameter quirks as SdkChildTradingClient.BuildFuturesExchangeParameters -
    // Bitget needs ProductType/MarginAsset explicitly, everything else just needs SettleAsset.
    private static ExchangeParameters BuildFuturesExchangeParameters(string exchange)
        => string.Equals(exchange, "Bitget", StringComparison.OrdinalIgnoreCase)
            ? new ExchangeParameters(new ExchangeParameter(exchange, "ProductType", "UsdtFutures"), new ExchangeParameter(exchange, "MarginAsset", "USDT"))
            : new ExchangeParameters(new ExchangeParameter(exchange, "SettleAsset", "USDT"));
}
