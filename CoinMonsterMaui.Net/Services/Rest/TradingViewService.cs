using CoinMonsterMaui.Net.Models;

namespace CoinMonsterMaui.Net.Services.Rest
{
    /// <summary>
    /// Calls the CryptoManager.Net server's TradingView bridge (CryptoManager.Net.Server/.../Controllers/
    /// TradingViewController.cs) - same anonymous, no-auth endpoint SymbolService/KlineService use, so this
    /// follows their exact pattern rather than introducing a different one.
    /// </summary>
    public class TradingViewService : RestService
    {
        public TradingViewService(HttpClient httpClient) : base(httpClient)
        {
        }

        /// <summary>
        /// Runs one indicator and returns its series, drawn objects and underlying candles. See
        /// TvStudyRequest's own doc comment (server side) for what <paramref name="historyBars"/> pages back
        /// beyond <paramref name="bars"/> - meant for backfilling <see cref="TradingViewIndicatorCache"/>'s
        /// gaps, not for a single live chart reload.
        /// </summary>
        public async Task GetStudyAsync(
            Func<ApiTradingViewStudy, Task> onSuccess,
            Func<string, Task> onError,
            string symbol,
            string interval,
            string pineId,
            string? pineVersion,
            int bars,
            int historyBars = 0)
        {
            var parameters = new Dictionary<string, string>
            {
                ["symbol"] = symbol,
                ["interval"] = interval,
                ["pineId"] = pineId,
                ["bars"] = bars.ToString()
            };

            if (!string.IsNullOrWhiteSpace(pineVersion))
            {
                parameters.Add("pineVersion", pineVersion);
            }

            if (historyBars > 0)
            {
                parameters.Add("historyBars", historyBars.ToString());
            }

            await GetAsync("TradingView/study", onSuccess, onError, parameters);
        }
    }
}
