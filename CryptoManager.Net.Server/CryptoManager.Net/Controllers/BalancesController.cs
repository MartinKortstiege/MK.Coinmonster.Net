using Bitunix.Net;
using Bitunix.Net.Clients;
using CryptoClients.Net.Interfaces;
using CryptoClients.Net.Models;
using CryptoExchange.Net.Authentication;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Caching;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Projections;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Models.Response;
using EFCore.BulkExtensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Linq.Expressions;

namespace CryptoManager.Net.Controllers
{
    [ApiController]
    [Route("[controller]")]
    [ResponseCache(Duration = 5, Location = ResponseCacheLocation.Client, VaryByQueryKeys = ["*"])]
    [ServerCache(Duration = 5)]
    public class BalancesController : ApiController
    {
        private readonly ILogger _logger;
        private readonly IExchangeUserClientProvider _clientProvider;

        public BalancesController(
            ILogger<BalancesController> logger,
            IExchangeUserClientProvider clientProvider,
            TrackerContext dbContext) : base(dbContext)
        {
            _logger = logger;
            _clientProvider = clientProvider;
        }

        [HttpGet("exchange")]
        public async Task<ApiResultPaged<IEnumerable<ApiBalance>>> ListExchangeAsync(
            string? query = null,
            string? asset = null,
            int? apiKeyId = null,
            string? exchange = null,
            string? orderBy = null,
            OrderDirection? orderDirection = null,
            int page = 1,
            int pageSize = 20)
        {
            // If apiKeyId is provided, use it to get the exchange
            if (apiKeyId != null)
            {
                var apiKey = await _dbContext.UserApiKeys.Where(x => x.UserId == UserId && x.Id == apiKeyId).SingleOrDefaultAsync();
                if (apiKey != null)
                    exchange = apiKey.Exchange;
            }

            var dbQuery = _dbContext.UserExchangeBalances(UserId, exchange, apiKeyId);
            if (!string.IsNullOrEmpty(query))
                dbQuery = dbQuery.Where(x => x.Asset.Contains(query));

            if (!string.IsNullOrEmpty(asset))
                dbQuery = dbQuery.Where(x => x.Asset == asset);

            if (string.IsNullOrEmpty(orderBy))
                orderBy = nameof(ApiBalance.UsdValue);

            Expression<Func<ExchangeBalanceValue, object?>> order = orderBy switch
            {
                nameof(ApiBalance.Available) => balance => balance.Available,
                nameof(ApiBalance.Total) => balance => balance.Total,
                nameof(ApiBalance.UsdValue) => balance => balance.UsdValue,
                nameof(ApiBalance.Exchange) => balance => balance.Exchange,
                nameof(ApiBalance.Asset) => balance => balance.Asset,
                nameof(ApiBalance.ApiKeyName) => balance => balance.ApiKeyName,
                _ => throw new ArgumentException(),
            };

            dbQuery = orderDirection == OrderDirection.Ascending
                ? dbQuery.OrderBy(order)
                : dbQuery.OrderByDescending(order);

            var total = await dbQuery.CountAsync();
            var x = dbQuery.Skip((page - 1) * pageSize).Take(pageSize).ToQueryString();
            var pageData = await dbQuery.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
            return ApiResultPaged<IEnumerable<ApiBalance>>.Ok(page, pageSize, total, pageData.Select(x => new ApiBalance
            {
                Exchange = x.Exchange,
                Asset = x.Asset,
                Available = x.Available,
                Total = x.Total,
                UsdValue = x.UsdValue,
                ApiKeyId = x.ApiKeyId,
                ApiKeyName = x.ApiKeyName
            }));
        }

        [HttpPost("update")]
        public async Task<ApiResult> UpdateAsync(int? apiKeyId = null, string? exchange = null)
        {
            if (!await CheckUserUpdateTopicAsync(UserUpdateType.Balances))
                return ApiResult.Ok();

            var apiKeysQuery = _dbContext.UserApiKeys.Where(x => x.UserId == UserId && !x.Invalid);
            if (apiKeyId.HasValue)
                apiKeysQuery = apiKeysQuery.Where(x => x.Id == apiKeyId.Value);
            if (!string.IsNullOrEmpty(exchange))
                apiKeysQuery = apiKeysQuery.Where(x => x.Exchange == exchange);

            var apiKeys = await apiKeysQuery.ToListAsync();
            if (!apiKeys.Any())
                return ApiResult.Error(ApiErrors.NoApiKeyConfigured);

            var dbBalances = new List<UserBalance>();
            foreach (var apiKey in apiKeys)
            {
                if (apiKey.Exchange.Equals(BitunixExchange.ExchangeName, StringComparison.OrdinalIgnoreCase))
                {
                    using var bitunixClient = new BitunixRestClient(options =>
                    {
                        options.ApiCredentials = new BitunixApiCredentials(apiKey.Key, apiKey.Secret);
                        options.Environment = BitunixEnvironment.Live;
                    });

                    var bitunixBalances = await bitunixClient.SpotApi.Account.GetBalancesAsync();
                    if (!bitunixBalances.Success)
                    {
                        _logger.LogWarning("Failed to get balances for user {UserId}, exchange {Exchange}, key {ApiKeyId}: {Error}",
                            UserId,
                            apiKey.Exchange,
                            apiKey.Id,
                            bitunixBalances.Error?.Message);
                        continue;
                    }

                    var nonZeroBitunixBalances = bitunixBalances.Data
                        .Where(x => x.Balance + x.BalanceLocked > 0)
                        .ToArray();

                    _logger.LogInformation("Retrieved {Count} non-zero Bitunix spot balances for user {UserId}, key {ApiKeyId}",
                        nonZeroBitunixBalances.Length,
                        UserId,
                        apiKey.Id);

                    dbBalances.AddRange(nonZeroBitunixBalances
                        .Select(x => new UserBalance
                        {
                            Id = $"{UserId}-{apiKey.Id}-{apiKey.Exchange}-{x.Asset}",
                            Exchange = apiKey.Exchange,
                            Asset = x.Asset,
                            Available = x.Balance,
                            Total = x.Balance + x.BalanceLocked,
                            UserId = UserId,
                            ApiKeyId = apiKey.Id
                        }));

                    foreach (var marginAsset in new[] { "USDT", "USDC" })
                    {
                        var futuresBalance = await bitunixClient.FuturesApi.Account.GetBalancesAsync(marginAsset);
                        if (!futuresBalance.Success)
                        {
                            _logger.LogDebug("Failed to get Bitunix futures balance for margin asset {MarginAsset}, user {UserId}, key {ApiKeyId}: {Error}",
                                marginAsset,
                                UserId,
                                apiKey.Id,
                                futuresBalance.Error?.Message);
                            continue;
                        }

                        var futuresTotal = futuresBalance.Data.Available + futuresBalance.Data.Frozen + futuresBalance.Data.Margin;
                        if (futuresTotal <= 0)
                            continue;

                        dbBalances.Add(new UserBalance
                        {
                            Id = $"{UserId}-{apiKey.Id}-{apiKey.Exchange}-{futuresBalance.Data.MarginAsset}",
                            Exchange = apiKey.Exchange,
                            Asset = futuresBalance.Data.MarginAsset,
                            Available = futuresBalance.Data.Available,
                            Total = futuresTotal,
                            UserId = UserId,
                            ApiKeyId = apiKey.Id
                        });
                    }

                    continue;
                }

                _clientProvider.ClearUserClients(UserId.ToString(), apiKey.Exchange);

                var environments = new Dictionary<string, string?> { { apiKey.Exchange, apiKey.Environment } };
                var credentials = new Dictionary<string, ApiCredentials>
                {
                    { apiKey.Exchange, ExchangeCredentials.CreateCredentialsForExchange(apiKey.Exchange, new DynamicCredentials(TradingMode.Spot, apiKey.Key, apiKey.Secret, apiKey.Pass)) }
                };
                var client = _clientProvider.GetRestClient(UserId.ToString(), ExchangeCredentials.CreateFrom(credentials), environments);

                var balanceResults = await client.GetBalancesAsync(new GetBalancesRequest(), new[] { apiKey.Exchange });

                foreach (var result in balanceResults.Where(x => x.Success))
                {
                    dbBalances.AddRange(result.Data.Select(x => new UserBalance
                    {
                        Id = $"{UserId}-{apiKey.Id}-{result.Exchange}-{x.Asset}",
                        Exchange = result.Exchange,
                        Asset = x.Asset,
                        Available = x.Available,
                        Total = x.Total,
                        UserId = UserId,
                        ApiKeyId = apiKey.Id
                    }));
                }
            }

            dbBalances = dbBalances
                .GroupBy(x => x.Id)
                .Select(g => new UserBalance
                {
                    Id = g.Key,
                    Exchange = g.First().Exchange,
                    Asset = g.First().Asset,
                    Available = g.Sum(x => x.Available),
                    Total = g.Sum(x => x.Total),
                    UserId = g.First().UserId,
                    ApiKeyId = g.First().ApiKeyId
                })
                .ToList();

            await _dbContext.BulkInsertOrUpdateAsync(dbBalances, new BulkConfig { WithHoldlock = false });
            _logger.LogInformation("Upserted {Count} balance rows for user {UserId}", dbBalances.Count, UserId);
            return ApiResult.Ok();
        }

        [HttpGet("futures/positions")]
        public async Task<ApiResultPaged<IEnumerable<ApiFuturePosition>>> ListFuturesPositionsAsync(
            string? query = null,
            int? apiKeyId = null,
            string? exchange = null,
            string? orderBy = null,
            OrderDirection? orderDirection = null,
            int page = 1,
            int pageSize = 20)
        {
            var apiKeyQuery = _dbContext.UserApiKeys.Where(x => x.UserId == UserId && !x.Invalid);
            if (apiKeyId.HasValue)
                apiKeyQuery = apiKeyQuery.Where(x => x.Id == apiKeyId.Value);
            if (!string.IsNullOrEmpty(exchange))
                apiKeyQuery = apiKeyQuery.Where(x => x.Exchange == exchange);

            var apiKeys = await apiKeyQuery.AsNoTracking().ToListAsync();
            if (!apiKeys.Any())
                return ApiResultPaged<IEnumerable<ApiFuturePosition>>.Ok(page, pageSize, 0, []);

            var defaultModes = new[]
            {
                TradingMode.PerpetualLinear,
                TradingMode.PerpetualInverse,
                TradingMode.DeliveryLinear,
                TradingMode.DeliveryInverse
            };

            var positions = new List<ApiFuturePosition>();
            var addedPositionKeys = new HashSet<string>();
            foreach (var key in apiKeys)
            {
                var modes = key.Exchange.Equals("Bybit", StringComparison.OrdinalIgnoreCase)
                    ? new[] { TradingMode.PerpetualLinear, TradingMode.PerpetualInverse }
                    : defaultModes;

                foreach (var mode in modes)
                {
                    if (key.Exchange.Equals(BitunixExchange.ExchangeName, StringComparison.OrdinalIgnoreCase))
                    {
                        // Bitunix is handled via direct client paths elsewhere; skip generic CryptoClients futures position path
                        continue;
                    }

                    var environments = new Dictionary<string, string?> { { key.Exchange, key.Environment } };
                    var credentials = new Dictionary<string, ApiCredentials>
                    {
                        {
                            key.Exchange,
                            ExchangeCredentials.CreateCredentialsForExchange(key.Exchange, new DynamicCredentials(mode, key.Key, key.Secret, key.Pass))
                        }
                    };

                    var client = _clientProvider.GetRestClient($"{UserId}-{key.Id}-{mode}", ExchangeCredentials.CreateFrom(credentials), environments);
                    var orderClient = client.GetFuturesOrderClient(mode, key.Exchange);
                    if (orderClient == null)
                        continue;

                    void AddPositions(IEnumerable<SharedPosition> data)
                    {
                        foreach (var position in data.Where(x => x.PositionSize != 0))
                        {
                            var symbol = GetPositionSymbol(position);
                            var side = GetPositionSide(position);
                            var liqPrice = GetLiquidationPrice(position);

                            // Do not include mode in dedupe key; some exchanges can return same position in multiple mode calls
                            var dedupeKey = $"{key.Id}-{symbol}-{side}-{Math.Abs(position.PositionSize)}-{position.AverageOpenPrice}";
                            if (!addedPositionKeys.Add(dedupeKey))
                                continue;

                            if (symbol == "-" || liqPrice == null)
                            {
                                _logger.LogDebug("Futures position incomplete for user {UserId}, exchange {Exchange}, key {ApiKeyId}, mode {Mode}. Raw Id: {Id}, Side: {Side}, Size: {Size}, Liq: {Liq}",
                                    UserId, key.Exchange, key.Id, mode, position.Id, position.PositionSide, position.PositionSize, position.LiquidationPrice);
                            }

                            var marginMode = GetMarginMode(position);

                            positions.Add(new ApiFuturePosition
                            {
                                ApiKeyId = key.Id,
                                ApiKeyName = key.Name,
                                Exchange = key.Exchange,
                                PositionId = symbol,
                                TradingMode = mode.ToString(),
                                PositionSide = side,
                                MarginMode = marginMode,
                                PositionSize = position.PositionSize,
                                AverageOpenPrice = position.AverageOpenPrice,
                                UnrealizedPnl = position.UnrealizedPnl,
                                LiquidationPrice = liqPrice,
                                Leverage = position.Leverage,
                                UpdateTime = position.UpdateTime
                            });
                        }
                    }

                    var bybitLinearMode = key.Exchange.Equals("Bybit", StringComparison.OrdinalIgnoreCase)
                        && mode == TradingMode.PerpetualLinear;

                    if (bybitLinearMode)
                    {
                        foreach (var settleAsset in new[] { "USDT", "USDC" })
                        {
                            var request = new GetPositionsRequest(mode, new ExchangeParameters(
                            [
                                new ExchangeParameter(key.Exchange, "SettleAsset", settleAsset),
                                new ExchangeParameter(key.Exchange, "Limit", 200)
                            ]));

                            var settleResult = await orderClient.GetPositionsAsync(request);
                            if (!settleResult.Success)
                            {
                                // Warning, not Debug - this used to be silently invisible at the default log
                                // level, turning a real auth/permission/IP-whitelist failure into "positions
                                // just don't show up, no error anywhere" for whoever hit it.
                                _logger.LogWarning("Failed to get futures positions for user {UserId}, exchange {Exchange}, key {ApiKeyId} ({KeyName}), environment {Environment}, mode {Mode}, settleAsset {SettleAsset}: {ErrorCode} {Error}",
                                    UserId, key.Exchange, key.Id, key.Name, key.Environment, mode, settleAsset, settleResult.Error?.ErrorCode, settleResult.Error?.Message);
                                continue;
                            }

                            AddPositions(settleResult.Data);
                        }

                        continue;
                    }

                    var result = await orderClient.GetPositionsAsync(new GetPositionsRequest(mode, new ExchangeParameters(
                    [
                        new ExchangeParameter(key.Exchange, "Limit", 200)
                    ])));
                    if (!result.Success)
                    {
                        _logger.LogWarning("Failed to get futures positions for user {UserId}, exchange {Exchange}, key {ApiKeyId} ({KeyName}), environment {Environment}, mode {Mode}: {ErrorCode} {Error}",
                            UserId, key.Exchange, key.Id, key.Name, key.Environment, mode, result.Error?.ErrorCode, result.Error?.Message);
                        continue;
                    }

                    AddPositions(result.Data);
                }
            }

            IEnumerable<ApiFuturePosition> data = positions;
            if (!string.IsNullOrEmpty(query))
                data = data.Where(x => x.ApiKeyName.Contains(query, StringComparison.OrdinalIgnoreCase)
                                    || x.Exchange.Contains(query, StringComparison.OrdinalIgnoreCase)
                                    || x.PositionId.Contains(query, StringComparison.OrdinalIgnoreCase));

            // Always sort by account and symbol for full position overview
            data = data
                .OrderBy(x => x.ApiKeyName)
                .ThenBy(x => x.PositionId)
                .ThenBy(x => x.PositionSide);

            var pageData = data.ToArray();
            var total = pageData.Length;
            return ApiResultPaged<IEnumerable<ApiFuturePosition>>.Ok(1, total, total, pageData);
        }

        // internal, not private - reused by FuturesController.GetPositionsAsync for the same
        // SharedPosition -> ApiFuturePosition mapping, so both use the same exchange-agnostic field extraction.
        internal static string GetPositionSide(SharedPosition position)
        {
            var side = position.PositionSide.ToString();

            if (string.Equals(side, "Buy", StringComparison.OrdinalIgnoreCase)
                || string.Equals(side, "Long", StringComparison.OrdinalIgnoreCase))
                return "Long";

            if (string.Equals(side, "Sell", StringComparison.OrdinalIgnoreCase)
                || string.Equals(side, "Short", StringComparison.OrdinalIgnoreCase))
                return "Short";

            return position.PositionSize < 0 ? "Short" : "Long";
        }

        internal static string GetPositionSymbol(SharedPosition position)
        {
            if (!string.IsNullOrWhiteSpace(position.Id) && position.Id != "0")
                return position.Id;

            var type = position.GetType();
            var symbolPropertyNames = new[] { "Symbol", "Instrument", "InstrumentId", "Pair", "Market", "Contract", "SymbolName" };
            foreach (var propertyName in symbolPropertyNames)
            {
                var prop = type.GetProperty(propertyName, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
                if (prop != null)
                {
                    var value = prop.GetValue(position);
                    if (value != null)
                        return value.ToString();
                }
            }

            return "N/A";
        }

        internal static decimal? GetLiquidationPrice(SharedPosition position)
        {
            if (position.LiquidationPrice.HasValue)
                return position.LiquidationPrice.Value;

            var type = position.GetType();
            var liqPricePropertyNames = new[] { "LiqPrice", "LiquidationPrice", "Liquidation_Price" };
            foreach (var propertyName in liqPricePropertyNames)
            {
                var prop = type.GetProperty(propertyName, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
                if (prop != null)
                {
                    var value = prop.GetValue(position);
                    if (value != null && decimal.TryParse(value.ToString(), out var liqPrice))
                        return liqPrice;
                }
            }

            return null;
        }

        /// <summary>Realized PnL accumulated so far on a still-OPEN position (e.g. from prior partial closes) -
        /// SharedPosition has no such field at all (only UnrealizedPnl), so this falls back to whatever the
        /// native per-exchange position model happens to expose, same reflection approach as GetLiquidationPrice/
        /// GetMarginMode. Best-effort: null (displayed as "-") when the exchange's adapter doesn't carry it.</summary>
        internal static decimal? GetRealizedPnl(SharedPosition position)
        {
            var type = position.GetType();
            var realizedPnlPropertyNames = new[] { "CumRealisedPnl", "CumRealizedPnl", "RealisedPnl", "RealizedPnl" };
            foreach (var propertyName in realizedPnlPropertyNames)
            {
                var prop = type.GetProperty(propertyName, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
                if (prop != null)
                {
                    var value = prop.GetValue(position);
                    if (value != null && decimal.TryParse(value.ToString(), out var realizedPnl))
                        return realizedPnl;
                }
            }

            return null;
        }

        /// <summary>The currently live, exchange-set native trailing-stop distance (an absolute price, not a
        /// percentage - see IChildTradingClient.SetNativeTrailingStopAsync's own doc comment), same
        /// reflection approach as GetRealizedPnl above - null for any exchange whose adapter doesn't carry
        /// one (everything except Bybit today, and Bybit itself whenever no trailing stop is currently set).
        /// Reads whatever's ACTUALLY live on the exchange right now, regardless of whether this app or the
        /// user set it directly there.</summary>
        internal static decimal? GetTrailingStopDistance(SharedPosition position)
        {
            var prop = position.GetType().GetProperty("TrailingStopDistance", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
            var value = prop?.GetValue(position);
            return value != null && decimal.TryParse(value.ToString(), out var distance) ? distance : null;
        }

        internal static string GetMarginMode(SharedPosition position)
        {
            var type = position.GetType();

            // Prefer tradeMode from API response: 0 = Cross Margin, 1 = Isolated Margin
            var tradeModeProp = type.GetProperty("TradeMode", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
            if (tradeModeProp != null)
            {
                var tradeModeValue = tradeModeProp.GetValue(position);
                if (tradeModeValue != null)
                {
                    if (int.TryParse(tradeModeValue.ToString(), out var tradeMode))
                    {
                        return tradeMode switch
                        {
                            0 => "Cross Margin",
                            1 => "Isolated Margin",
                            _ => tradeModeValue.ToString() ?? "-"
                        };
                    }

                    var tradeModeText = tradeModeValue.ToString();
                    if (!string.IsNullOrWhiteSpace(tradeModeText))
                    {
                        if (tradeModeText.Contains("isol", StringComparison.OrdinalIgnoreCase))
                            return "Isolated Margin";
                        if (tradeModeText.Contains("cross", StringComparison.OrdinalIgnoreCase))
                            return "Cross Margin";
                        return tradeModeText;
                    }
                }
            }

            // Fallback to explicit margin mode/type only (do not use hedge/position mode)
            var fallbackNames = new[] { "MarginMode", "MarginType", "Isolated" };
            foreach (var name in fallbackNames)
            {
                var prop = type.GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
                if (prop == null)
                    continue;

                var value = prop.GetValue(position);
                if (value == null)
                    continue;

                if (value is bool isolated)
                    return isolated ? "Isolated Margin" : "Cross Margin";

                var text = value.ToString();
                if (string.IsNullOrWhiteSpace(text))
                    continue;

                if (text.Contains("isol", StringComparison.OrdinalIgnoreCase))
                    return "Isolated Margin";
                if (text.Contains("cross", StringComparison.OrdinalIgnoreCase))
                    return "Cross Margin";

                return text;
            }

            return "-";
        }
    }
}
