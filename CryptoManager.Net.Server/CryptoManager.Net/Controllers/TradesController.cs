using Bitunix.Net;
using Bitunix.Net.Clients;
using CryptoClients.Net.Interfaces;
using CryptoClients.Net.Models;
using CryptoExchange.Net.Authentication;
using CryptoExchange.Net.Objects.Errors;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Caching;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Models.Response;
using EFCore.BulkExtensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace CryptoManager.Net.Controllers
{
    [Route("[controller]")]
    public class TradesController : ApiController
    {
        private readonly ILogger _logger;
        private readonly IExchangeUserClientProvider _clientProvider;

        public TradesController(ILogger<TradesController> logger, IExchangeUserClientProvider clientProvider, TrackerContext dbContext)
            : base(dbContext)
        {
            _logger = logger;
            _clientProvider = clientProvider;
        }

        [HttpGet("history")]
        [ResponseCache(Duration = 1, Location = ResponseCacheLocation.None, NoStore = true)]
        public async Task<ApiResult<IEnumerable<ApiTradeHistoryItem>>> GetHistoryAsync(int apiKeyId, string? symbol = null, int limit = 100)
        {
            var apiKey = await _dbContext.UserApiKeys
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.UserId == UserId && x.Id == apiKeyId && !x.Invalid);

            if (apiKey == null)
                return ApiResult<IEnumerable<ApiTradeHistoryItem>>.Error(ApiErrors.NoApiKeyConfigured);

            var (baseAsset, quoteAsset, exchangeSymbol) = ParseFuturesSymbol(symbol);
            if (string.IsNullOrWhiteSpace(baseAsset) || string.IsNullOrWhiteSpace(quoteAsset))
                return ApiResult<IEnumerable<ApiTradeHistoryItem>>.Error(ErrorType.InvalidParameter, null, "Invalid symbol filter");

            var safeLimit = Math.Min(Math.Max(limit, 1), 100);

            if (apiKey.Exchange.Equals(BitunixExchange.ExchangeName, StringComparison.OrdinalIgnoreCase))
            {
                using var bitunixClient = new BitunixRestClient(options =>
                {
                    options.ApiCredentials = new BitunixApiCredentials(apiKey.Key, apiKey.Secret);
                    options.Environment = BitunixEnvironment.Live;
                });

                var userTradesResult = await bitunixClient.FuturesApi.Trading.GetUserTradesAsync(
                    symbol: exchangeSymbol,
                    limit: safeLimit);

                if (!userTradesResult.Success)
                {
                    _logger.LogWarning("Failed to retrieve Bitunix futures user trades for user {UserId}, apiKeyId {ApiKeyId}, symbol {Symbol}: {Error}",
                        UserId,
                        apiKeyId,
                        exchangeSymbol,
                        userTradesResult.Error?.Message);

                    return ApiResult<IEnumerable<ApiTradeHistoryItem>>.Error(
                        ErrorType.Unknown,
                        userTradesResult.Error?.Code?.ToString(),
                        userTradesResult.Error?.Message ?? "Failed to retrieve trade history");
                }

                var trades = userTradesResult.Data?.Trades ?? [];
                _logger.LogInformation("Retrieved {Count} Bitunix futures user trades for user {UserId}, apiKeyId {ApiKeyId}, symbol {Symbol}",
                    trades.Length,
                    UserId,
                    apiKeyId,
                    exchangeSymbol);

                var mappedBitunix = trades
                    .OrderByDescending(x => x.CreateTime)
                    .Select((x, index) =>
                    {
                        var value = x.Price * x.Quantity;
                        var leverage = x.Leverage.HasValue ? (decimal?)x.Leverage.Value : null;
                        var usedMargin = leverage.HasValue && leverage.Value > 0
                            ? value / leverage.Value
                            : value;

                        decimal? profitPercent = null;
                        if (x.RealizedPnl.HasValue && usedMargin > 0)
                            profitPercent = x.RealizedPnl.Value / usedMargin * 100m;

                        var symbolText = string.IsNullOrWhiteSpace(x.Symbol) ? exchangeSymbol : x.Symbol;
                        var quoteAsset = symbolText.EndsWith("USDC", StringComparison.OrdinalIgnoreCase) ? "USDC" : "USDT";
                        var direction = GetDirectionText(x.Side?.ToString(), null, x.ReduceOnly);

                        return new ApiTradeHistoryItem
                        {
                            Number = index + 1,
                            Symbol = symbolText,
                            Instrument = $"{quoteAsset} Perpetuals",
                            Type = "Futures",
                            OrderType = x.OrderType.ToString(),
                            Direction = direction,
                            Leverage = leverage,
                            Amount = x.Quantity,
                            UsdtValue = value,
                            FilledPrice = x.Price,
                            FilledType = "Trade",
                            TradingFeeUsdt = x.Fee,
                            Opened = x.CreateTime,
                            Closed = x.CreateTime,
                            TransactionTime = x.CreateTime,
                            TransactionId = x.TradeId,
                            ProfitUsdt = x.RealizedPnl,
                            ProfitPercent = profitPercent
                        };
                    })
                    .ToArray();

                return ApiResult<IEnumerable<ApiTradeHistoryItem>>.Ok(mappedBitunix);
            }

            var environments = new Dictionary<string, string?> { { apiKey.Exchange, apiKey.Environment } };
            var credentials = new Dictionary<string, ApiCredentials>
            {
                {
                    apiKey.Exchange,
                    ExchangeCredentials.CreateCredentialsForExchange(apiKey.Exchange, new DynamicCredentials(TradingMode.PerpetualLinear, apiKey.Key, apiKey.Secret, apiKey.Pass))
                }
            };
            var client = _clientProvider.GetRestClient(UserId.ToString(), ExchangeCredentials.CreateFrom(credentials), environments);

            var sharedSymbol = new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset);
            var futuresTradesResult = await client.GetFuturesUserTradesAsync(apiKey.Exchange, new GetUserTradesRequest(sharedSymbol, limit: safeLimit));
            if (!futuresTradesResult)
                return ApiResult<IEnumerable<ApiTradeHistoryItem>>.Error(futuresTradesResult.Error!.ErrorType, futuresTradesResult.Error.ErrorCode, futuresTradesResult.Error.Message);

            var tradesData = futuresTradesResult.Data.ToArray();
            var orderInfo = new Dictionary<string, SharedFuturesOrder>();
            foreach (var orderId in tradesData.Select(x => x.OrderId).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct()!)
            {
                var orderResult = await client.GetFuturesOrderAsync(apiKey.Exchange, new GetOrderRequest(sharedSymbol, orderId!));
                if (!orderResult)
                    continue;

                orderInfo[orderId!] = orderResult.Data;
            }

            var mapped = tradesData
                .OrderByDescending(x => x.Timestamp)
                .Select((x, index) =>
                {
                    var symbolText = x.SharedSymbol == null ? exchangeSymbol : $"{x.SharedSymbol.BaseAsset}{x.SharedSymbol.QuoteAsset}";
                    var value = x.Price * x.Quantity;

                    orderInfo.TryGetValue(x.OrderId ?? string.Empty, out var order);
                    var leverage = order?.Leverage;
                    var usedMargin = leverage.HasValue && leverage.Value > 0 ? value / leverage.Value : value;
                    decimal? profitPercent = null;
                    if (x.Fee.HasValue && usedMargin > 0)
                        profitPercent = (0m - x.Fee.Value) / usedMargin * 100m;

                    return new ApiTradeHistoryItem
                    {
                        Number = index + 1,
                        Symbol = symbolText,
                        Instrument = $"{quoteAsset} Perpetuals",
                        Type = "Futures",
                        OrderType = order?.OrderType.ToString() ?? "Market",
                        Direction = GetDirectionText(order?.Side.ToString() ?? x.Side?.ToString(), order?.PositionSide.ToString(), order?.ReduceOnly),
                        Leverage = leverage,
                        Amount = x.Quantity,
                        UsdtValue = value,
                        FilledPrice = x.Price,
                        FilledType = "Trade",
                        TradingFeeUsdt = x.Fee,
                        Opened = order?.CreateTime ?? x.Timestamp,
                        Closed = order?.UpdateTime ?? x.Timestamp,
                        TransactionTime = x.Timestamp,
                        TransactionId = x.Id,
                        ProfitUsdt = null,
                        ProfitPercent = profitPercent
                    };
                })
                .ToArray();

            return ApiResult<IEnumerable<ApiTradeHistoryItem>>.Ok(mapped);
        }

        private static (string BaseAsset, string QuoteAsset, string ExchangeSymbol) ParseFuturesSymbol(string? symbol)
        {
            var input = (symbol ?? string.Empty).Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(input))
                return (string.Empty, string.Empty, string.Empty);

            input = input.Replace("/", string.Empty).Replace("-", string.Empty).Replace("_", string.Empty).Replace(" ", string.Empty);

            if (input.EndsWith("USDT", StringComparison.OrdinalIgnoreCase) && input.Length > 4)
            {
                var baseAsset = input[..^4];
                return (baseAsset, "USDT", $"{baseAsset}USDT");
            }

            if (input.EndsWith("USDC", StringComparison.OrdinalIgnoreCase) && input.Length > 4)
            {
                var baseAsset = input[..^4];
                return (baseAsset, "USDC", $"{baseAsset}USDC");
            }

            return (input, "USDT", $"{input}USDT");
        }

        [HttpGet]
        [ResponseCache(Duration = 3, Location = ResponseCacheLocation.Client, VaryByQueryKeys = ["*"])]
        [ServerCache(Duration = 3)]
        public async Task<ApiResultPaged<IEnumerable<ApiUserTrade>>> ListAsync(
            string? symbolId = null,
            string? orderId = null,
            string? orderBy = null,
            OrderDirection? orderDirection = null,
            int page = 1,
            int pageSize = 20)
        {
            var dbQuery = _dbContext.UserTrades.Where(x => x.UserId == UserId);
            if (!string.IsNullOrEmpty(symbolId))
                dbQuery = dbQuery.Where(x => x.SymbolId == symbolId);

            if (!string.IsNullOrEmpty(orderId))
                dbQuery = dbQuery.Where(x => x.OrderId == orderId);

            if (string.IsNullOrEmpty(orderBy))
                orderBy = nameof(ApiOrder.CreateTime);

            Expression<Func<UserTrade, object?>> order = orderBy switch
            {
                nameof(UserTrade.CreateTime) => trade => trade.CreateTime,
                _ => throw new ArgumentException(),
            };

            dbQuery = orderDirection == OrderDirection.Ascending
                ? dbQuery.OrderBy(order)
                : dbQuery.OrderByDescending(order);

            var total = await dbQuery.CountAsync();
            var pageData = await dbQuery.Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync();

            return ApiResultPaged<IEnumerable<ApiUserTrade>>.Ok(page, pageSize, total, pageData.Select(x => new ApiUserTrade
            {
                Exchange = x.Exchange,
                SymbolId = x.SymbolId,
                CreateTime = x.CreateTime,
                OrderSide = x.Side,
                Id = x.Id,
                Fee = x.Fee,
                FeeAsset = x.FeeAsset,
                Price = x.Price,
                Quantity = x.Quantity,
                Role = x.Role
            }));
        }

        [HttpPost("update")]
        public async Task<ApiResult> UpdateAsync(string symbolId, int apiKeyId, string? orderId = null)
        {
            if (!await CheckUserUpdateTopicAsync(UserUpdateType.ClosedOrders))
                return ApiResult.Ok();

            var symbolData = symbolId.Split("-");
            var apiKey = await _dbContext.UserApiKeys.Where(x => x.UserId == UserId && !x.Invalid && x.Id == apiKeyId).SingleOrDefaultAsync();
            if (apiKey == null)
                return ApiResult.Error(ApiErrors.NoApiKeyConfigured);

            if (apiKey.Exchange != symbolData[0])
            {
                _logger.LogDebug("API key exchange {Exchange} does not match symbol exchange {SymbolExchange}", apiKey.Exchange, symbolData[0]);
                return ApiResult.Error(ErrorType.InvalidOperation, null, "API key exchange does not match symbol");
            }

            var environments = new Dictionary<string, string?>() { { apiKey.Exchange, apiKey.Environment } };
            var credentials = new Dictionary<string, ApiCredentials>()
            {
                {
                    apiKey.Exchange,
                    ExchangeCredentials.CreateCredentialsForExchange(apiKey.Exchange, new DynamicCredentials(TradingMode.Spot, apiKey.Key, apiKey.Secret, apiKey.Pass))
                }
            };
            var client = _clientProvider.GetRestClient(UserId.ToString(), ExchangeCredentials.CreateFrom(credentials), environments);

            ExchangeWebResult<SharedUserTrade[]> userTrades;
            if (!string.IsNullOrEmpty(orderId))
            {
                var orderIdData = orderId.Split("-");
                userTrades = await client.GetSpotOrderTradesAsync(symbolData[0], new GetOrderTradesRequest(new SharedSymbol(TradingMode.Spot, symbolData[1], symbolData[2]), orderIdData[4]));

            }
            else
            {
                userTrades = await client.GetSpotUserTradesAsync(symbolData[0], new GetUserTradesRequest(new SharedSymbol(TradingMode.Spot, symbolData[1], symbolData[2])));
            }

            if (!userTrades)
                return ApiResult.Error(userTrades.Error!.ErrorType, userTrades.Error.ErrorCode, userTrades.Error.Message);

            var dbTrades = userTrades.Data.Select(x => new UserTrade
            {
                Id = $"{UserId}-{userTrades.Exchange}-{x.SharedSymbol!.BaseAsset}-{x.SharedSymbol!.QuoteAsset}-{x.Id}",
                UserId = UserId,
                OrderId = $"{UserId}-{userTrades.Exchange}-{x.SharedSymbol!.BaseAsset}-{x.SharedSymbol!.QuoteAsset}-{x.OrderId}",
                SymbolId = $"{userTrades.Exchange}-{x.SharedSymbol!.BaseAsset}-{x.SharedSymbol!.QuoteAsset}",
                CreateTime = x.Timestamp,
                Exchange = userTrades.Exchange,
                Fee = x.Fee,
                FeeAsset = x.FeeAsset,
                Price = x.Price,
                Quantity = x.Quantity,
                Role = x.Role,
                TradeId = x.Id,
                Side = x.Side
            });

            await _dbContext.BulkInsertOrUpdateAsync(dbTrades, new BulkConfig { WithHoldlock = false });
            return ApiResult.Ok();
        }

        private static string GetDirectionText(string? sideText, string? positionSideText, bool? reduceOnly)
        {
            var side = sideText?.Trim();
            var pos = positionSideText?.Trim();

            var isBuy = string.Equals(side, "Buy", StringComparison.OrdinalIgnoreCase);
            var isSell = string.Equals(side, "Sell", StringComparison.OrdinalIgnoreCase);
            var isLong = !string.IsNullOrWhiteSpace(pos) && pos.Contains("Long", StringComparison.OrdinalIgnoreCase);
            var isShort = !string.IsNullOrWhiteSpace(pos) && pos.Contains("Short", StringComparison.OrdinalIgnoreCase);

            if (reduceOnly == true)
            {
                if (isBuy)
                    return "Close Short";
                if (isSell)
                    return "Close Long";
            }

            if (isLong)
                return isSell ? "Close Long" : "Open Long";

            if (isShort)
                return isBuy ? "Close Short" : "Open Short";

            if (isBuy)
                return "Open Long";

            if (isSell)
                return "Open Short";

            return "-";
        }

    }
}
