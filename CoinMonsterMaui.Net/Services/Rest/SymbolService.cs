using CoinMonsterMaui.Net.Models;

namespace CoinMonsterMaui.Net.Services.Rest
{
    public class SymbolService : RestService
    {
        public SymbolService(HttpClient httpClient) : base(httpClient)
        {
        }

        public async Task GetSymbolsAsync(
            Func<Page<ApiSymbol>, Task> onSuccess,
            Func<string, Task> onError,
            string? sort = null,
            int? pageSize = null,
            string? quoteAsset = null,
            string? exchange = null)
        {
            var parameters = new Dictionary<string, string>();
            if (!string.IsNullOrEmpty(sort))
            {
                parameters.Add("orderBy", sort);
            }

            if (pageSize != null)
            {
                parameters.Add("pageSize", pageSize.ToString()!);
            }

            if (!string.IsNullOrEmpty(quoteAsset))
            {
                parameters.Add("quoteAsset", quoteAsset);
            }

            if (!string.IsNullOrEmpty(exchange))
            {
                parameters.Add("exchange", exchange);
            }

            await GetPageAsync("symbols", onSuccess, onError, parameters);
        }
    }
}
