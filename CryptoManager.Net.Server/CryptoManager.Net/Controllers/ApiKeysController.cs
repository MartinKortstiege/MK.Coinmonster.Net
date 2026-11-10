using Bitunix.Net;
using Bitunix.Net.Clients;
using CryptoClients.Net;
using CryptoClients.Net.Interfaces;
using CryptoClients.Net.Models;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.Objects.Errors;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.ApiModels.Requests;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Models.Requests;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.Safety;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Net;

namespace CryptoManager.Net.Controllers
{
    [ApiController]
    [Route("[controller]")]
    public class ApiKeysController : ApiController
    {
        private readonly ILogger _logger;
        private readonly IExchangeUserClientProvider _clientProvider;
        private readonly IAccountResolver _accountResolver;
        private readonly DemoOnlyGuard _demoOnlyGuard;

        public ApiKeysController(ILogger<ApiKeysController> logger, TrackerContext dbContext, IExchangeUserClientProvider clientProvider, IAccountResolver accountResolver, DemoOnlyGuard demoOnlyGuard) : base(dbContext)
        {
            _logger = logger;
            _clientProvider = clientProvider;
            _accountResolver = accountResolver;
            _demoOnlyGuard = demoOnlyGuard;
        }

        [HttpGet]
        public async Task<ApiResultPaged<IEnumerable<ApiApiKey>>> ListAsync(int page = 1, int pageSize = 10)
        {
            var query = _dbContext.UserApiKeys.Where(x => x.UserId == UserId).OrderBy(x => x.Exchange).ThenBy(x => x.Name);

            var total = await query.CountAsync();
            var keys = await query.Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync();
            return ApiResultPaged<IEnumerable<ApiApiKey>>.Ok(page, pageSize, total, keys.Select(x => new ApiApiKey
            {
                Id = x.Id,
                Name = x.Name,
                Exchange = x.Exchange,
                Environment = x.Environment!,
                Key = x.Key,
                Invalid = x.Invalid,
                ForeignFeePct = x.ForeignFeePct
            }));
        }

        [HttpGet("configured")]
        public async Task<ApiResult<Dictionary<int, string>>> GetApiKeysConfiguredAsync()
        {
            var query = await _dbContext.UserApiKeys.Where(x => x.UserId == UserId).OrderBy(x => x.Exchange).ThenBy(x => x.Name).ToListAsync();

            return ApiResult<Dictionary<int, string>>.Ok(query.ToDictionary(x => x.Id, x => $"{x.Exchange} - {x.Name}"));
        }

        [HttpPost]
        public async Task<ApiResult<int>> AddAsync(AddApiKeyRequest request)
        {
            var environment = request.Environment ?? TradeEnvironmentNames.Live;
            if (!_demoOnlyGuard.Allows(request.Exchange, environment))
            {
                _logger.LogWarning("{Message}", _demoOnlyGuard.RejectionMessage(request.Exchange, environment));
                return ApiResult<int>.Error(ErrorType.InvalidOperation, null, _demoOnlyGuard.RejectionMessage(request.Exchange, environment));
            }

            var existingKey = await _dbContext.UserApiKeys.Where(x => x.UserId == UserId && x.Exchange == request.Exchange && x.Name == request.Name).AsNoTracking().SingleOrDefaultAsync();
            if (existingKey != null)
            {
                _logger.LogDebug("Key already exists for user {User} on exchange {Exchange} with name {Name}", UserId, request.Exchange, request.Name);
                return ApiResult<int>.Error(ErrorType.InvalidOperation, null, $"Key already exists for exchange {request.Exchange} with name {request.Name}");
            }

            var secret = WebUtility.UrlDecode(request.Secret)
                .Replace(' ', '+') // + char gets decoded to space
                .Replace("\\n", "\n");
            var newKey = new UserApiKey
            {
                UserId = UserId,
                Name = request.Name,
                Exchange = request.Exchange,
                Environment = environment,
                Key = request.Key,
                Secret = secret,
                Pass = request.Pass,
                ForeignFeePct = request.ForeignFeePct
            };
            _dbContext.UserApiKeys.Add(newKey);
            await _dbContext.SaveChangesAsync();

            _clientProvider.ClearUserClients(UserId.ToString(), request.Exchange);
            return ApiResult<int>.Ok(newKey.Id);
        }

        [HttpPost("validate/{id}")]
        public async Task<ApiResult<bool>> ValidateAsync(int id)
        {
            var existingKey = await _dbContext.UserApiKeys.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (existingKey == null)
            {
                _logger.LogDebug("Key {id} not found for user {User}", id, UserId);
                return ApiResult<bool>.Error(ErrorType.Unknown, "404", $"Key not found");
            }

            if (existingKey.Invalid)
            {
                _logger.LogDebug("Key {id} for user {User} already marked as invalid", id, UserId);
                return ApiResult<bool>.Error(new ApiError(ErrorType.Unauthorized, null, "Invalid credentials"));
            }

            if (!_demoOnlyGuard.Allows(existingKey.Exchange, existingKey.Environment))
                return ApiResult<bool>.Error(new ApiError(ErrorType.InvalidOperation, null, _demoOnlyGuard.RejectionMessage(existingKey.Exchange, existingKey.Environment)));

            if (IsBitunix(existingKey.Exchange))
            {
                var (valid, errorMessage) = await ValidateBitunixAsync(existingKey.Key, existingKey.Secret);
                if (!valid)
                {
                    _logger.LogWarning("Validate failed for key {id} user {User} exchange {Exchange}: {ErrorMessage}",
                        id,
                        UserId,
                        existingKey.Exchange,
                        errorMessage);

                    existingKey.Invalid = true;
                    await _dbContext.SaveChangesAsync();
                    return ApiResult<bool>.Error(new ApiError(ErrorType.Unauthorized, null, "Invalid credentials"));
                }

                return ApiResult<bool>.Ok(true);
            }

            // No real exchange to call - Simulator credentials are never used to authenticate anywhere,
            // so there's nothing to fail here.
            if (IsSimulator(existingKey.Exchange))
                return ApiResult<bool>.Ok(true);

            var environments = new Dictionary<string, string?> { { existingKey.Exchange, existingKey.Environment } };
            var client = new ExchangeRestClient(options => options.ApiEnvironments = environments);
            client.SetApiCredentials(ExchangeCredentials.CreateFrom(existingKey.Exchange, ExchangeCredentials.CreateCredentialsForExchange(existingKey.Exchange, new DynamicCredentials(TradingMode.Spot, existingKey.Key, existingKey.Secret, existingKey.Pass))));

            var balanceClient = client.GetBalancesClient(TradingMode.Spot, existingKey.Exchange);
            if (balanceClient == null)
            {
                _logger.LogWarning("Validate failed for key {id} user {User}: Balance client not available for exchange {Exchange}", id, UserId, existingKey.Exchange);
                return ApiResult<bool>.Error(new ApiError(ErrorType.InvalidOperation, null, "Balance client not available"));
            }

            var result = await balanceClient.GetBalancesAsync(new GetBalancesRequest());
            if (!result.Success)
            {
                _logger.LogWarning("Validate failed for key {id} user {User} exchange {Exchange}: {ErrorType} {ErrorCode} {ErrorMessage}",
                    id,
                    UserId,
                    existingKey.Exchange,
                    result.Error?.ErrorType,
                    result.Error?.ErrorCode,
                    result.Error?.Message);

                existingKey.Invalid = true;
                await _dbContext.SaveChangesAsync();
                return ApiResult<bool>.Error(new ApiError(ErrorType.Unauthorized, null, "Invalid credentials"));
            }

            var withdrawViolation = await CheckWithdrawPermissionAsync(client, existingKey.Exchange, HttpContext.RequestAborted);
            if (withdrawViolation != null)
            {
                _logger.LogWarning("Validate rejected for key {id} user {User} exchange {Exchange}: {Reason}", id, UserId, existingKey.Exchange, withdrawViolation);

                existingKey.Invalid = true;
                await _dbContext.SaveChangesAsync();
                return ApiResult<bool>.Error(ApiErrors.ApiKeyHasWithdrawPermission(existingKey.Exchange));
            }

            return ApiResult<bool>.Ok(result.Success);
        }

        [HttpPost("validate")]
        public async Task<ApiResult<bool>> ValidateAsync(string exchange, string environment, string apiKey, string apiSecret, string? apiPass = null)
        {
            apiSecret = WebUtility.UrlDecode(apiSecret)
                .Replace(' ', '+') // + char gets decoded to space
                .Replace("\\n", "\n");

            if (!_demoOnlyGuard.Allows(exchange, environment))
                return ApiResult<bool>.Error(new ApiError(ErrorType.InvalidOperation, null, _demoOnlyGuard.RejectionMessage(exchange, environment)));

            if (IsBitunix(exchange))
            {
                var (valid, errorMessage) = await ValidateBitunixAsync(apiKey, apiSecret);
                if (!valid)
                {
                    _logger.LogWarning("Validate failed for user {User} exchange {Exchange}: {ErrorMessage}", UserId, exchange, errorMessage);
                    return ApiResult<bool>.Error(new ApiError(ErrorType.Unauthorized, null, "Invalid credentials"));
                }

                return ApiResult<bool>.Ok(true);
            }

            if (IsSimulator(exchange))
                return ApiResult<bool>.Ok(true);

            var client = new ExchangeRestClient(options => options.ApiEnvironments = new Dictionary<string, string?> { { exchange, environment } });
            try
            {
                // The removed SetApiCredentials(string, string, string, string?) overload used to validate
                // eagerly and throw ArgumentException("apiPass") for a missing required passphrase before ever
                // touching the network - ExchangeCredentials.CreateCredentialsForExchange no longer does this
                // (confirmed live: it happily builds credentials with an empty passphrase for Bitget, deferring
                // to the exchange's own auth failure instead), so that same check is replicated explicitly here
                // via GetDynamicCredentialInfo (Param2 is always the passphrase slot for every exchange that has
                // one) to keep the specific PassphraseRequired error instead of a generic "Invalid credentials".
                var credentialInfo = ExchangeCredentials.GetDynamicCredentialInfo(TradingMode.Spot, exchange);
                if (credentialInfo.Param2Required && string.IsNullOrEmpty(apiPass))
                {
                    _logger.LogWarning("Validate failed for user {User} exchange {Exchange}: missing required passphrase", UserId, exchange);
                    return ApiResult<bool>.Error(ApiErrors.PassphraseRequired);
                }

                client.SetApiCredentials(ExchangeCredentials.CreateFrom(exchange, ExchangeCredentials.CreateCredentialsForExchange(exchange, new DynamicCredentials(TradingMode.Spot, apiKey, apiSecret, apiPass))));
            }
            catch (ArgumentException aex)
            {
                _logger.LogWarning(aex, "Validate failed for user {User} exchange {Exchange}: invalid argument {ParamName}", UserId, exchange, aex.ParamName);
                return ApiResult<bool>.Error(new ApiError(ErrorType.Unauthorized, null, "Invalid credentials"));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Validate failed for user {User} exchange {Exchange}: exception while setting credentials", UserId, exchange);
                return ApiResult<bool>.Error(new ApiError(ErrorType.Unauthorized, null, "Invalid credentials"));
            }

            var balanceClient = client.GetBalancesClient(TradingMode.Spot, exchange);
            if (balanceClient == null)
            {
                _logger.LogWarning("Validate failed for user {User} exchange {Exchange}: Balance client not available", UserId, exchange);
                return ApiResult<bool>.Error(new ApiError(ErrorType.InvalidOperation, null, "Balance client not available"));
            }

            var result = await balanceClient.GetBalancesAsync(new GetBalancesRequest());
            if (!result.Success)
            {
                _logger.LogWarning("Validate failed for user {User} exchange {Exchange}: {ErrorType} {ErrorCode} {ErrorMessage}",
                    UserId,
                    exchange,
                    result.Error?.ErrorType,
                    result.Error?.ErrorCode,
                    result.Error?.Message);

                return ApiResult<bool>.Error(new ApiError(ErrorType.Unauthorized, null, "Invalid credentials"));
            }

            var withdrawViolation = await CheckWithdrawPermissionAsync(client, exchange, HttpContext.RequestAborted);
            if (withdrawViolation != null)
            {
                _logger.LogWarning("Validate rejected for user {User} exchange {Exchange}: {Reason}", UserId, exchange, withdrawViolation);
                return ApiResult<bool>.Error(ApiErrors.ApiKeyHasWithdrawPermission(exchange));
            }

            return ApiResult<bool>.Ok(result.Success);
        }

        [HttpDelete("{id}")]
        public async Task<ApiResult> DeleteAsync(int id)
        {
            var existingKey = await _dbContext.UserApiKeys.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (existingKey == null)
                return ApiResult.Ok();

            var blockingGroupName = await _accountResolver.FindBlockingCopyGroupNameAsync(UserId, id);
            if (blockingGroupName != null)
                return ApiResult.Error(ApiErrors.ApiKeyInUse(blockingGroupName));

            var blockingSignalGroupName = await _accountResolver.FindBlockingSignalGroupNameForChildAsync(UserId, id);
            if (blockingSignalGroupName != null)
                return ApiResult.Error(ApiErrors.ApiKeyInUseBySignalLink(blockingSignalGroupName));

            _dbContext.UserApiKeys.Remove(existingKey);
            try
            {
                await _dbContext.SaveChangesAsync();
            }
            catch (DbUpdateException ex)
            {
                // Confirmed live (E2E suite): any key that's ever had a balance snapshot recorded - which
                // happens for essentially every connected account via the routine background balance polling,
                // completely independent of Copytrading - trips FK_UserBalances_UserApiKeys_ApiKeyId and would
                // otherwise surface as an unhandled 500 with a raw EF/SqlException message. Graceful, typed
                // error instead, mirroring the ApiKeyInUse check just above for the Copytrading case.
                _logger.LogWarning(ex, "ApiKeysController: delete blocked for key {Id} by a database reference (likely recorded balance/trade history)", id);
                return ApiResult.Error(ApiErrors.ApiKeyHasHistory);
            }

            return ApiResult.Ok();
        }

        [HttpPut("{id}")]
        public async Task<ApiResult> UpdateAsync(int id, UpdateApiKeyRequest request)
        {
            var existingKey = await _dbContext.UserApiKeys.Where(x => x.UserId == UserId && x.Id == id).SingleOrDefaultAsync();
            if (existingKey == null)
            {
                _logger.LogDebug("Key {id} not found for user {User}", id, UserId);
                return ApiResult.Error(ErrorType.Unknown, "404", "Key not found");
            }

            var environment = request.Environment ?? TradeEnvironmentNames.Live;
            if (!_demoOnlyGuard.Allows(existingKey.Exchange, environment))
            {
                _logger.LogWarning("{Message}", _demoOnlyGuard.RejectionMessage(existingKey.Exchange, environment));
                return ApiResult.Error(ErrorType.InvalidOperation, null, _demoOnlyGuard.RejectionMessage(existingKey.Exchange, environment));
            }

            // Check if the name is being changed to one that already exists for the same exchange
            if (existingKey.Name != request.Name)
            {
                var duplicateName = await _dbContext.UserApiKeys
                    .Where(x => x.UserId == UserId && x.Exchange == existingKey.Exchange && x.Name == request.Name && x.Id != id)
                    .AsNoTracking()
                    .AnyAsync();

                if (duplicateName)
                {
                    _logger.LogDebug("Key already exists for user {User} on exchange {Exchange} with name {Name}", UserId, existingKey.Exchange, request.Name);
                    return ApiResult.Error(ErrorType.InvalidOperation, null, $"Key already exists for exchange {existingKey.Exchange} with name {request.Name}");
                }
            }

            var secret = WebUtility.UrlDecode(request.Secret)
                .Replace(' ', '+') // + char gets decoded to space
                .Replace("\\n", "\n");

            existingKey.Name = request.Name;
            existingKey.Environment = environment;
            existingKey.Key = request.Key;
            existingKey.Secret = secret;
            existingKey.Pass = request.Pass;
            existingKey.ForeignFeePct = request.ForeignFeePct;
            existingKey.Invalid = false; // Reset invalid flag when updating

            await _dbContext.SaveChangesAsync();

            _clientProvider.ClearUserClients(UserId.ToString(), existingKey.Exchange);
            return ApiResult.Ok();
        }

        private static bool IsSimulator(string exchange)
            => exchange.Equals("Simulator", StringComparison.OrdinalIgnoreCase);

        private static bool IsBitunix(string exchange)
            => exchange.Equals(BitunixExchange.ExchangeName, StringComparison.OrdinalIgnoreCase);

        private static async Task<(bool Success, string? ErrorMessage)> ValidateBitunixAsync(string apiKey, string apiSecret)
        {
            using var client = new BitunixRestClient(options =>
            {
                options.ApiCredentials = new BitunixApiCredentials(apiKey, apiSecret);
                options.Environment = BitunixEnvironment.Live;
            });

            // Validate using an authenticated trading endpoint which can succeed even when no balance is present
            var btcResult = await client.FuturesApi.Trading.GetOrderHistoryAsync(symbol: "BTCUSDT", limit: 1);
            if (btcResult.Success)
                return (true, null);

            // Fallback symbol in case a market is temporarily unavailable
            var ethResult = await client.FuturesApi.Trading.GetOrderHistoryAsync(symbol: "ETHUSDT", limit: 1);
            if (ethResult.Success)
                return (true, null);

            return (false, btcResult.Error?.Message ?? ethResult.Error?.Message ?? "Unknown validation error");
        }

        /// <summary>
        /// Rejects an API key that has withdraw permission - for security, a compromised app/server should
        /// only ever be able to trade, never drain funds via withdrawal. Exchange-specific since
        /// CryptoExchange.Net's shared SharedApis has no generic "get this key's own permissions" interface
        /// (confirmed via SDK reflection against 11.2.1 - no IApiKeyRestClient or similar exists). Bybit and
        /// Bitget both expose a native call that reports this; Bitunix's SDK has no permissions-query
        /// endpoint at all (only the withdraw/transfer action endpoints themselves), so Bitunix keys pass
        /// through unchecked here, same as Simulator (no real exchange to ask). Neither Bybit nor Bitget has
        /// a distinct "deposit" permission scope - confirmed live via their API docs, deposits are
        /// inbound-only and not something an API key can be restricted from - "withdraw" is the only real
        /// risk this needs to catch. Returns null when no violation was found OR the permissions call itself
        /// couldn't be completed (fails open on the check, not on a confirmed violation - the primary
        /// balance-based validation already proved the credentials themselves work).
        /// </summary>
        private static async Task<string?> CheckWithdrawPermissionAsync(ExchangeRestClient client, string exchange, CancellationToken ct)
        {
            if (exchange.Equals("Bybit", StringComparison.OrdinalIgnoreCase))
            {
                var result = await client.Bybit.V5Api.Account.GetApiKeyInfoAsync(ct);
                if (result.Success && result.Data.Permissions.Wallet.Any(x => x.Equals("Withdraw", StringComparison.OrdinalIgnoreCase)))
                    return "Wallet permission \"Withdraw\" is enabled";

                return null;
            }

            if (exchange.Equals("Bitget", StringComparison.OrdinalIgnoreCase))
            {
                var result = await client.Bitget.SpotApiV2.Account.GetAccountInfoAsync(ct);
                if (result.Success && result.Data.Permissions.Any(x => x.Contains("withdraw", StringComparison.OrdinalIgnoreCase)))
                    return "Account authority \"withdraw\" is enabled";

                return null;
            }

            return null;
        }
    }
}
