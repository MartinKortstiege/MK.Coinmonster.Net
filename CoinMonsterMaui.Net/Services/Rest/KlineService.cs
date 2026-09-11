using CoinMonsterMaui.Net.Models;

namespace CoinMonsterMaui.Net.Services.Rest
{
    public class KlineService : RestService
    {
        public KlineService(HttpClient httpClient) : base(httpClient)
        {
        }

        public async Task GetKlinesAsync(
            Func<IEnumerable<ApiKline>, Task> onSuccess,
            Func<string, Task> onError,
            string symbolId,
            string interval,
            DateTime? startTime = null,
            int? limit = null)
        {
            var parameters = new Dictionary<string, string>
            {
                ["symbolId"] = symbolId,
                ["interval"] = interval
            };
            if (startTime != null)
            {
                parameters.Add("startTime", startTime.Value.ToString("O"));
            }

            if (limit != null)
            {
                parameters.Add("limit", limit.ToString()!);
            }

            await GetAsync("klines", onSuccess, onError, parameters);
        }
    }
}
