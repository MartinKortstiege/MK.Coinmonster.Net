using MudBlazor;
using CryptoManager.Net.UI.Authorization;
using CryptoManager.Net.UI.Models;
using CryptoManager.Net.UI.Models.ApiModels.Response;

namespace CryptoManager.Net.UI.Services.Rest
{
    public class KlineService : RestService
    {
        public KlineService(AuthStateProvider authStateProvider, HttpClient httpClient, ISnackbar snackbar)
            : base(authStateProvider, httpClient, snackbar)
        {
        }

        public async Task GetKlinesAsync(
            Func<IEnumerable<ApiKline>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            string symbolId,
            string interval,
            DateTime? startTime = null,
            DateTime? endTime = null,
            int? limit = null)
        {
            var parameters = new Dictionary<string, string>
            {
                ["symbolId"] = symbolId,
                ["interval"] = interval
            };
            if (startTime != null)
                parameters.Add("startTime", startTime.Value.ToString("O"));
            if (endTime != null)
                parameters.Add("endTime", endTime.Value.ToString("O"));
            if (limit != null)
                parameters.Add("limit", limit.ToString()!);

            await GetAsync("klines", onSuccess, onError ?? (x => NotifyError("Get Klines", x)), false, parameters);
        }
    }
}
