using Mko.CryptoSeeker.Services.CryptoManagerClient.Auth;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Dto;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Dto.Requests;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Internal;
using System.Net.Http.Json;

namespace Mko.CryptoSeeker.Services.CryptoManagerClient
{
    /// <summary>
    /// Typed REST client for the CryptoManager server API. <see cref="HttpClient.BaseAddress"/> is expected
    /// to already be set by the caller (DI's AddHttpClient in MAUI, manual construction in Console).
    /// </summary>
    public class CryptoManagerRestClient(HttpClient httpClient, ICryptoManagerAuthStore authStore) : IDisposable
    {
        public async Task<ApiResult<ApiUser>> LoginAsync(string email, string password, CancellationToken ct = default)
        {
            var response = await httpClient.PostAsJsonAsync("users/login", new LoginRequest { Email = email, Password = password }, CryptoManagerJson.Options, ct);
            var result = await ReadAsync<ApiResult<ApiUser>>(response, ct);
            if (result.Success && result.Data != null)
                await authStore.SetJwtAsync(result.Data.Jwt);
            return result;
        }

        public async Task<ApiResult<ApiUser>> RefreshAsync(CancellationToken ct = default)
        {
            var response = await httpClient.PostAsync("users/refresh", null, ct);
            var result = await ReadAsync<ApiResult<ApiUser>>(response, ct);
            if (result.Success && result.Data != null)
                await authStore.SetJwtAsync(result.Data.Jwt);
            return result;
        }

        public async Task<ApiResult> LogoutAsync(CancellationToken ct = default)
        {
            var response = await httpClient.PostAsync("users/logout", null, ct);
            var result = await ReadAsync<ApiResult>(response, ct);
            await authStore.SetJwtAsync(null);
            return result;
        }

        public async Task<ApiResult<IEnumerable<ApiKline>>> GetKlinesAsync(
            string symbolId,
            string interval,
            DateTime? startTime = null,
            DateTime? endTime = null,
            int? limit = null,
            CancellationToken ct = default)
        {
            var query = new QueryStringBuilder()
                .Add("symbolId", symbolId)
                .Add("interval", interval)
                .Add("startTime", startTime?.ToString("O"))
                .Add("endTime", endTime?.ToString("O"))
                .Add("limit", limit?.ToString());

            var response = await httpClient.GetAsync($"Klines{query}", ct);
            return await ReadAsync<ApiResult<IEnumerable<ApiKline>>>(response, ct);
        }

        public async Task<ApiResultPaged<IEnumerable<ApiSymbol>>> GetSymbolsAsync(string? exchange = null, CancellationToken ct = default)
        {
            var query = string.IsNullOrEmpty(exchange) ? string.Empty : $"?exchange={Uri.EscapeDataString(exchange)}";
            var response = await httpClient.GetAsync($"Symbols{query}", ct);
            return await ReadAsync<ApiResultPaged<IEnumerable<ApiSymbol>>>(response, ct);
        }

        public async Task<ApiResult<ApiSymbol>> GetSymbolAsync(string symbolId, CancellationToken ct = default)
        {
            var response = await httpClient.GetAsync($"Symbols/{Uri.EscapeDataString(symbolId)}", ct);
            return await ReadAsync<ApiResult<ApiSymbol>>(response, ct);
        }

        public async Task<ApiResultPaged<IEnumerable<ApiBalance>>> GetBalancesAsync(string? exchange = null, int pageSize = 100, CancellationToken ct = default)
        {
            var query = new QueryStringBuilder()
                .Add("exchange", exchange)
                .Add("pageSize", pageSize.ToString());

            var response = await httpClient.GetAsync($"Balances/exchange{query}", ct);
            return await ReadAsync<ApiResultPaged<IEnumerable<ApiBalance>>>(response, ct);
        }

        public async Task<ApiResultPaged<IEnumerable<ApiOrder>>> GetOpenOrdersAsync(string? exchange = null, string? baseAsset = null, string? quoteAsset = null, int pageSize = 100, CancellationToken ct = default)
            => await GetOrdersAsync("orders/open", exchange, baseAsset, quoteAsset, pageSize, ct);

        public async Task<ApiResultPaged<IEnumerable<ApiOrder>>> GetClosedOrdersAsync(string? exchange = null, string? baseAsset = null, string? quoteAsset = null, int pageSize = 100, CancellationToken ct = default)
            => await GetOrdersAsync("orders/closed", exchange, baseAsset, quoteAsset, pageSize, ct);

        private async Task<ApiResultPaged<IEnumerable<ApiOrder>>> GetOrdersAsync(string path, string? exchange, string? baseAsset, string? quoteAsset, int pageSize, CancellationToken ct)
        {
            var query = new QueryStringBuilder()
                .Add("exchange", exchange)
                .Add("baseAsset", baseAsset)
                .Add("quoteAsset", quoteAsset)
                .Add("pageSize", pageSize.ToString());

            var response = await httpClient.GetAsync($"{path}{query}", ct);
            return await ReadAsync<ApiResultPaged<IEnumerable<ApiOrder>>>(response, ct);
        }

        public async Task<ApiResultPaged<IEnumerable<ApiUserTrade>>> GetTradesAsync(string? symbolId = null, int pageSize = 100, CancellationToken ct = default)
        {
            var query = new QueryStringBuilder()
                .Add("symbolId", symbolId)
                .Add("pageSize", pageSize.ToString());

            var response = await httpClient.GetAsync($"Trades{query}", ct);
            return await ReadAsync<ApiResultPaged<IEnumerable<ApiUserTrade>>>(response, ct);
        }

        private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) where T : ApiResult, new()
        {
            var result = await response.Content.ReadFromJsonAsync<T>(CryptoManagerJson.Options, ct);
            if (result != null)
                return result;

            return new T
            {
                Success = false,
                Errors = [new ApiError { Type = ErrorType.Unknown, Message = $"Unexpected empty response ({(int)response.StatusCode})" }]
            };
        }

        public void Dispose() => httpClient.Dispose();
    }
}
