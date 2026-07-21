using CryptoClients.Net.Interfaces;
using CryptoClients.Net.Models;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;

namespace CryptoManager.Net.Copytrading
{
    public class SdkChildTradingClientFactory : IChildTradingClientFactory
    {
        private readonly IExchangeUserClientProvider _clientProvider;

        public SdkChildTradingClientFactory(IExchangeUserClientProvider clientProvider)
        {
            _clientProvider = clientProvider;
        }

        public IChildTradingClient Create(UserApiKey childAccount, TradingMode tradingMode)
            => new SdkChildTradingClient(_clientProvider, childAccount, tradingMode);
    }

    public class SdkChildTradingClient : IChildTradingClient
    {
        private readonly IExchangeRestClient _client;
        private readonly UserApiKey _account;
        private readonly TradingMode _tradingMode;

        public SdkChildTradingClient(IExchangeUserClientProvider clientProvider, UserApiKey account, TradingMode tradingMode)
        {
            _account = account;
            _tradingMode = tradingMode;

            var apiCredential = ExchangeCredentials.CreateCredentialsForExchange(account.Exchange, new DynamicCredentials(tradingMode, account.Key, account.Secret, account.Pass));
            var credentials = ExchangeCredentials.CreateFrom(account.Exchange, apiCredential);
            var environments = new Dictionary<string, string?> { { account.Exchange, account.Environment } };
            _client = clientProvider.GetRestClient(account.UserId.ToString(), credentials, environments);
        }

        public async Task<IReadOnlyList<SymbolRules>> GetAllSymbolRulesAsync(CancellationToken ct)
        {
            if (_tradingMode == TradingMode.Spot)
            {
                var result = await _client.GetSpotSymbolsAsync(_account.Exchange, new GetSymbolsRequest(_tradingMode), ct);
                if (!result.Success)
                    return [];

                return result.Data.Select(x => new SymbolRules(x.BaseAsset, x.QuoteAsset, x.Trading, x.MinTradeQuantity, x.MinNotionalValue, x.QuantityStep, x.QuantityDecimals)).ToList();
            }
            else
            {
                var result = await _client.GetFuturesSymbolsAsync(_account.Exchange, new GetSymbolsRequest(_tradingMode), ct);
                if (!result.Success)
                    return [];

                return result.Data.Select(x => new SymbolRules(x.BaseAsset, x.QuoteAsset, x.Trading, x.MinTradeQuantity, x.MinNotionalValue, x.QuantityStep, x.QuantityDecimals)).ToList();
            }
        }

        public async Task<ExchangeWebResult<string>> PlaceMarketOrderAsync(string baseAsset, string quoteAsset, SharedOrderSide side, decimal quantity, string clientOrderId, decimal? referencePrice, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);

            if (_tradingMode == TradingMode.Spot)
            {
                // Some exchanges require a price to be sent even for market orders so they can calculate a
                // slippage and simulate a market order even if the exchange doesn't directly support it.
                // Same check OrdersController.PlaceOrderAsync already uses for user-placed orders.
                decimal? price = null;
                var orderClient = _client.GetSpotOrderClient(_account.Exchange);
                if (orderClient != null && orderClient.PlaceSpotOrderOptions.RequiredOptionalParameters.Any(x => x.Name == nameof(PlaceSpotOrderRequest.Price)))
                    price = referencePrice;

                var result = await _client.PlaceSpotOrderAsync(_account.Exchange, new PlaceSpotOrderRequest(symbol, side, SharedOrderType.Market, SharedQuantity.Base(quantity), price, null, clientOrderId), ct);
                return result.As(result.Data?.Id!);
            }
            else
            {
                decimal? futuresPrice = null;
                var futuresOrderClient = _client.GetFuturesOrderClient(_tradingMode, _account.Exchange);
                if (futuresOrderClient != null && futuresOrderClient.PlaceFuturesOrderOptions.RequiredOptionalParameters.Any(x => x.Name == nameof(PlaceFuturesOrderRequest.Price)))
                    futuresPrice = referencePrice;

                var result = await _client.PlaceFuturesOrderAsync(_account.Exchange, new PlaceFuturesOrderRequest(symbol, side, SharedOrderType.Market, SharedQuantity.Base(quantity), futuresPrice, clientOrderId: clientOrderId), ct);
                return result.As(result.Data?.Id!);
            }
        }

        public async Task<ChildOrderSnapshot?> GetOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);

            if (_tradingMode == TradingMode.Spot)
            {
                var result = await _client.GetSpotOrderAsync(_account.Exchange, new GetOrderRequest(symbol, orderId), ct);
                if (!result.Success)
                    return null;

                return new ChildOrderSnapshot(result.Data.OrderId, result.Data.ClientOrderId, result.Data.Status, result.Data.AveragePrice, result.Data.QuantityFilled?.QuantityInBaseAsset);
            }
            else
            {
                var result = await _client.GetFuturesOrderAsync(_account.Exchange, new GetOrderRequest(symbol, orderId), ct);
                if (!result.Success)
                    return null;

                return new ChildOrderSnapshot(result.Data.OrderId, result.Data.ClientOrderId, result.Data.Status, result.Data.AveragePrice, result.Data.QuantityFilled?.QuantityInBaseAsset);
            }
        }

        public async Task<IReadOnlyList<ChildOrderSnapshot>> GetOpenOrdersAsync(string baseAsset, string quoteAsset, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);

            if (_tradingMode == TradingMode.Spot)
            {
                var result = await _client.GetSpotOpenOrdersAsync(_account.Exchange, new GetOpenOrdersRequest(symbol), ct);
                if (!result.Success)
                    return [];

                return result.Data.Select(x => new ChildOrderSnapshot(x.OrderId, x.ClientOrderId, x.Status, x.AveragePrice, x.QuantityFilled?.QuantityInBaseAsset)).ToList();
            }
            else
            {
                var result = await _client.GetFuturesOpenOrdersAsync(_account.Exchange, new GetOpenOrdersRequest(symbol), ct);
                if (!result.Success)
                    return [];

                return result.Data.Select(x => new ChildOrderSnapshot(x.OrderId, x.ClientOrderId, x.Status, x.AveragePrice, x.QuantityFilled?.QuantityInBaseAsset)).ToList();
            }
        }

        public async Task<bool> CancelOrderAsync(string baseAsset, string quoteAsset, string orderId, CancellationToken ct)
        {
            var symbol = new SharedSymbol(_tradingMode, baseAsset, quoteAsset);

            var result = _tradingMode == TradingMode.Spot
                ? await _client.CancelSpotOrderAsync(_account.Exchange, new CancelOrderRequest(symbol, orderId), ct)
                : await _client.CancelFuturesOrderAsync(_account.Exchange, new CancelOrderRequest(symbol, orderId), ct);

            return result.Success;
        }
    }
}
