using CoinMonsterMaui.Net.Data;
using CoinMonsterMaui.Net.Models;
using CoinMonsterMaui.Net.Services.Rest;

namespace CoinMonsterMaui.Net.Services.ChartAdapters
{
    /// <summary>
    /// Ties <see cref="TradingViewIndicatorCache"/> (storage + gap detection) and <see cref="TradingViewService"/>
    /// (the actual server call) together for the future backtesting feature: given a wanted historical
    /// range, serves whatever bars are already cached and only fetches the missing part from the server,
    /// instead of re-pulling the whole range on every run.
    /// </summary>
    /// <remarks>
    /// Not wired into any page yet (no backtesting UI exists) - this is the foundation for it. Only
    /// indicators that actually plot a time series are useful here ("Anker Indikator", "Wellenanker"); an
    /// indicator whose result is drawn objects only ("Liquidation Levels") will just cache an empty bar
    /// list forever, which is harmless but pointless.
    /// </remarks>
    public class AppTradingViewIndicatorProvider
    {
        private readonly TradingViewIndicatorCache _cache;
        private readonly TradingViewService _service;

        public AppTradingViewIndicatorProvider(TradingViewIndicatorCache cache, TradingViewService service)
        {
            _cache = cache;
            _service = service;
        }

        /// <summary>
        /// Returns every cached bar in [<paramref name="fromUtc"/>, <paramref name="toUtc"/>], backfilling
        /// from the server first if the cache doesn't reach back far enough.
        /// </summary>
        /// <remarks>
        /// The server has no "give me exactly this date range" call, only "the most recent
        /// <c>bars</c> candles, optionally with <c>historyBars</c> more behind them" (TvStudyRequest) - so
        /// the gap is expressed as an estimated bar count from <paramref name="interval"/>, not a literal
        /// date range. A gap right at "now" (the common case: the cache's newest bar is a bit stale) is
        /// covered by <paramref name="recentBars"/> alone; an older gap additionally pages back via
        /// historyBars.
        /// </remarks>
        public async Task<List<CachedTvBar>> GetBarsAsync(
            string symbol,
            TimeSpan interval,
            string pineId,
            string? pineVersion,
            DateTime fromUtc,
            DateTime toUtc,
            int recentBars = 300)
        {
            var resolvedVersion = string.IsNullOrWhiteSpace(pineVersion) ? "last" : pineVersion;
            var earliestCached = await _cache.GetEarliestOpenTimeAsync(symbol, interval, pineId, resolvedVersion);

            if (earliestCached is null || earliestCached > fromUtc)
            {
                var totalBarsNeeded = EstimateBarCount(interval, fromUtc, toUtc);
                var historyBars = Math.Max(0, totalBarsNeeded - recentBars);
                await FetchAndCacheAsync(symbol, interval, pineId, pineVersion, recentBars, historyBars);
            }

            return await _cache.GetRangeAsync(symbol, interval, pineId, resolvedVersion, fromUtc, toUtc);
        }

        private async Task FetchAndCacheAsync(
            string symbol, TimeSpan interval, string pineId, string? pineVersion, int bars, int historyBars)
        {
            ApiTradingViewStudy? study = null;
            await _service.GetStudyAsync(
                s => { study = s; return Task.CompletedTask; },
                _ => Task.CompletedTask,
                TradingViewSymbols.ToTradingViewSymbol(symbol),
                ChartIntervals.Strings.TryGetValue(interval, out var key) ? key : $"{(int)interval.TotalMinutes}",
                pineId,
                pineVersion,
                bars,
                historyBars);

            if (study is null)
            {
                return;
            }

            await _cache.UpsertBarsAsync(symbol, interval, study.PineId, study.PineVersion, study.Bars);
            await _cache.SetScriptAsync(
                study.PineId,
                study.PineVersion,
                new CachedTvScript(study.Description, study.PlotNames.ToList(), study.Plots.ToList()));
        }

        /// <summary>How many candles [fromUtc, toUtc] spans at this interval, +1 for the boundary bar.</summary>
        private static int EstimateBarCount(TimeSpan interval, DateTime fromUtc, DateTime toUtc) =>
            interval <= TimeSpan.Zero
                ? 0
                : (int)Math.Ceiling((toUtc - fromUtc).TotalMinutes / interval.TotalMinutes) + 1;
    }
}
