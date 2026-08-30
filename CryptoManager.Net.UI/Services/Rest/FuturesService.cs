using MudBlazor;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.UI.Authorization;
using CryptoManager.Net.UI.Models.ApiModels.Response;

namespace CryptoManager.Net.UI.Services.Rest
{
    public class FuturesService : RestService
    {
        public FuturesService(AuthStateProvider authStateProvider, HttpClient httpClient, ISnackbar snackbar) : base(authStateProvider, httpClient, snackbar)
        {
        }

        public async Task GetAccountsAsync(
            Func<IEnumerable<ApiFuturesAccountSummary>, Task> onSuccess,
            Func<ApiError, Task>? onError)
        {
            await GetAsync("futures/apikeys", onSuccess, onError ?? (x => NotifyError("Get Futures Accounts", x)), true);
        }

        public async Task GetBalanceAsync(
            Func<ApiChildAccountBalance, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId)
        {
            await GetAsync($"futures/apikeys/{apiKeyId}/balance", onSuccess, onError ?? (x => NotifyError("Get Futures Balance", x)), true);
        }

        public async Task GetPositionsAsync(
            Func<IEnumerable<ApiFuturePosition>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId)
        {
            await GetAsync($"futures/apikeys/{apiKeyId}/positions", onSuccess, onError ?? (x => NotifyError("Get Futures Positions", x)), true);
        }

        public async Task ClosePositionAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId,
            string symbol,
            SharedPositionSide side)
        {
            await PostAsync($"futures/apikeys/{apiKeyId}/positions/{symbol}/close?side={side}", onSuccess, onError ?? (x => NotifyError("Close Futures Position", x)), true);
        }

        public async Task SetPositionTpSlAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId,
            string symbol,
            SharedPositionSide side,
            decimal? tpPrice,
            decimal? slPrice)
        {
            var path = $"futures/apikeys/{apiKeyId}/positions/{symbol}/set-tpsl?side={side}";
            if (tpPrice != null)
                path += $"&tpPrice={tpPrice.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            if (slPrice != null)
                path += $"&slPrice={slPrice.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            await PostAsync(path, onSuccess, onError ?? (x => NotifyError("Set Futures Position TP/SL", x)), true);
        }

        public async Task SetTrailingTpAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId,
            string symbol,
            SharedPositionSide side,
            decimal? activationPrice,
            decimal? distance)
        {
            var path = $"futures/apikeys/{apiKeyId}/positions/{symbol}/trailing-tp?side={side}";
            if (activationPrice != null)
                path += $"&activationPrice={activationPrice.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            if (distance != null)
                path += $"&distance={distance.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            await PostAsync(path, onSuccess, onError ?? (x => NotifyError("Set Futures Trailing TP", x)), true);
        }

        /// <summary>Live prices for this account's currently open positions - backs FuturesPositionsTable's
        /// ~1s-polled "Price" column. Errors are swallowed (empty result) like every other GetAsync call in
        /// this service - a failed price poll shouldn't spam an error toast every second.</summary>
        public async Task GetPricesAsync(
            Func<Dictionary<string, decimal>, Task> onSuccess,
            int apiKeyId)
        {
            await GetAsync($"futures/apikeys/{apiKeyId}/prices", onSuccess, error => Task.CompletedTask, true);
        }

        public async Task GetPerformanceAsync(
            Func<ApiFuturesPerformance, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId)
        {
            await GetAsync($"futures/apikeys/{apiKeyId}/performance", onSuccess, onError ?? (x => NotifyError("Get Futures Performance", x)), true);
        }

        public async Task GetPerformanceChartAsync(
            Func<ApiFuturesPerformanceChart, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId,
            string period,
            int? year = null,
            int? month = null)
        {
            var parameters = new Dictionary<string, string> { ["period"] = period };
            if (year != null)
                parameters["year"] = year.Value.ToString();
            if (month != null)
                parameters["month"] = month.Value.ToString();

            await GetAsync($"futures/apikeys/{apiKeyId}/performance-chart", onSuccess, onError ?? (x => NotifyError("Get Futures Performance Chart", x)), true, parameters);
        }

        public async Task GetCalendarAsync(
            Func<IEnumerable<ApiFuturesCalendarDay>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId,
            int year,
            int month)
        {
            var parameters = new Dictionary<string, string> { ["year"] = year.ToString(), ["month"] = month.ToString() };
            await GetAsync($"futures/apikeys/{apiKeyId}/calendar", onSuccess, onError ?? (x => NotifyError("Get Futures Calendar", x)), true, parameters);
        }

        public async Task GetPnlBySymbolAsync(
            Func<IEnumerable<ApiFuturesSymbolPnl>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId,
            string period = "7d")
        {
            var parameters = new Dictionary<string, string> { ["period"] = period };
            await GetAsync($"futures/apikeys/{apiKeyId}/pnl-by-symbol", onSuccess, onError ?? (x => NotifyError("Get Futures Pnl By Symbol", x)), true, parameters);
        }

        public async Task GetPnlHistoryAsync(
            Func<ApiFuturesTradePage, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId,
            int page = 1,
            int pageSize = 50,
            string? symbol = null)
        {
            var parameters = new Dictionary<string, string> { ["page"] = page.ToString(), ["pageSize"] = pageSize.ToString() };
            if (symbol != null)
                parameters["symbol"] = symbol;
            await GetAsync($"futures/apikeys/{apiKeyId}/pnl-history", onSuccess, onError ?? (x => NotifyError("Get Futures Pnl History", x)), true, parameters);
        }

        public async Task GetOrderHistoryAsync(
            Func<ApiFuturesTradePage, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId,
            int page = 1,
            int pageSize = 50)
        {
            var parameters = new Dictionary<string, string> { ["page"] = page.ToString(), ["pageSize"] = pageSize.ToString() };
            await GetAsync($"futures/apikeys/{apiKeyId}/order-history", onSuccess, onError ?? (x => NotifyError("Get Futures Order History", x)), true, parameters);
        }

        /// <summary>"Gesamt" (combined) P&amp;L tab - environment is "live" or "demo", matching every other
        /// Live/Demo bucketing already used client-side (FuturesDashboardPage.razor's LiveAccounts/DemoAccounts).</summary>
        public async Task GetTotalPnlHistoryAsync(
            Func<ApiFuturesTradePage, Task> onSuccess,
            Func<ApiError, Task>? onError,
            string environment,
            int page = 1,
            int pageSize = 50)
        {
            var parameters = new Dictionary<string, string> { ["environment"] = environment, ["page"] = page.ToString(), ["pageSize"] = pageSize.ToString() };
            await GetAsync("futures/apikeys/total/pnl-history", onSuccess, onError ?? (x => NotifyError("Get Futures Total Pnl History", x)), true, parameters);
        }

        /// <summary>See GetTotalPnlHistoryAsync - the "Gesamt" Orderhistory tab.</summary>
        public async Task GetTotalOrderHistoryAsync(
            Func<ApiFuturesTradePage, Task> onSuccess,
            Func<ApiError, Task>? onError,
            string environment,
            int page = 1,
            int pageSize = 50)
        {
            var parameters = new Dictionary<string, string> { ["environment"] = environment, ["page"] = page.ToString(), ["pageSize"] = pageSize.ToString() };
            await GetAsync("futures/apikeys/total/order-history", onSuccess, onError ?? (x => NotifyError("Get Futures Total Order History", x)), true, parameters);
        }
    }
}
