using CoinMonsterMaui.Net.Data;
using CryptoManager.Net.Indicators;
using CoinMonsterMaui.Net.Models;
using CoinMonsterMaui.Net.Services.Rest;
using CryptoManager.Net.Charts.Abstractions;

namespace CoinMonsterMaui.Net.Services.ChartAdapters
{
    /// <summary>
    /// Client-side counterpart to (a deliberately not-yet-built) server-side indicator computation for the
    /// Web app: here, ALL available indicators/checks are computed locally from whatever candles
    /// AppChartDataProvider already handed to TradingChartPage - see <see cref="IndicatorCachePayload"/>'s
    /// own doc comment for the payload shape. Recomputes on every call (recomputing over ~1000 candles is
    /// cheap, and always-fresh avoids any risk of serving stale indicator values after a live ticker
    /// update) but memoizes the last result in-memory per instance so the 3 calls TradingChartPage makes
    /// per reload (GetIndicatorsAsync/GetChecksAsync/GetHeikinAshiAsync) don't each trigger their own
    /// recompute. There used to be a SQLite-backed disk cache (IndicatorCache) alongside this memoization -
    /// removed because nothing ever read it back (it only ever got written to, fire-and-forget); this
    /// class's own in-memory memoization already covers the one access pattern that actually exists.
    ///
    /// Implements <see cref="IIndicatorBackgroundStatus"/> for the Day/Week/Month VWAP variants specifically
    /// - each needs history reaching back to the real calendar period start, which the fast display-interval
    /// candle window frequently doesn't cover (see PeriodicVwap's own doc comment). Rather than block every
    /// indicator push on that extra fetch (slowing down candles/every other indicator too) or show a
    /// silently wrong "VWAP since window start" value in the meantime, that variant is simply left empty
    /// until a background fetch fills in the missing history, at which point DataReady fires so
    /// TradingChartPage can re-pull and show it - see EnsureBackgroundVwapAsync.
    ///
    /// With <see cref="AppFeatures.TradingViewIndicators"/> on, the TradingView indicators
    /// (<see cref="AppTradingViewChartIndicators"/>) are appended to the local series - same background
    /// pattern (DataReady/StatusChanged are simply forwarded), and <see cref="IIndicatorVisibilityAware"/> so
    /// nothing is fetched from TradingView for an indicator switched off in the menu.
    /// </summary>
    public class AppIndicatorDataProvider : IIndicatorDataProvider, IIndicatorBackgroundStatus, IIndicatorVisibilityAware
    {
        private static readonly (string Key, string DisplayName, ChartPane Pane, string ColorHex, Func<IndicatorCachePayload, double?[]> Select)[] LineIndicators =
        [
            ("dema20", "DEMA 20", ChartPane.Overlay, "#fa0511", p => p.Dema20),
            ("dema50", "DEMA 50", ChartPane.Overlay, "#020afa", p => p.Dema50),
            ("vwapDay", "VWAP - D", ChartPane.Overlay, "#f0b90b", p => p.VwapDay),
            ("vwapWeek", "VWAP - W", ChartPane.Overlay, "#0ecb81", p => p.VwapWeek),
            ("vwapMonth", "VWAP - M", ChartPane.Overlay, "#8a2be2", p => p.VwapMonth),
            ("vwapAth", "VWAP - ATH", ChartPane.Overlay, "#ff8c00", p => p.VwapAllTimeHigh),
            ("vwapSwingHigh", "VWAP - SH", ChartPane.Overlay, "#e91e63", p => p.VwapSwingHigh),
            ("vwapSwingLow", "VWAP - SL", ChartPane.Overlay, "#00bcd4", p => p.VwapSwingLow),
            ("pocDay", "POC - Vortag", ChartPane.Overlay, "#ff5722", p => p.PocDay),
            ("pocWeek", "POC - Vorwoche", ChartPane.Overlay, "#9c27b0", p => p.PocWeek),
            ("macdSignal", "MACD Signal", ChartPane.Macd, "#fa0511", p => p.MacdSignal),
            ("macdTrend", "MACD", ChartPane.Macd, "#020afa", p => p.MacdLine),
            ("rsi14", "RSI 14", ChartPane.Rsi, "#fa0511", p => p.Rsi14),
            ("rsi7", "RSI 7", ChartPane.Rsi, "#033dfc", p => p.Rsi7),
        ];

        private static readonly (IndicatorMath.VwapResetPeriod Period, string Label)[] PeriodicVwapVariants =
        [
            (IndicatorMath.VwapResetPeriod.Day, "Tages-VWAP"),
            (IndicatorMath.VwapResetPeriod.Week, "Wochen-VWAP"),
            (IndicatorMath.VwapResetPeriod.Month, "Monats-VWAP"),
        ];

        private readonly KlineService _klineService;
        private readonly AppConfiguration _config;
        private readonly AppTradingViewChartIndicators _tradingView;

        private string? _lastSymbol;
        private TimeSpan _lastInterval;
        private int _lastCandleCount;
        private DateTime _lastEarliestOpenTime;
        private DateTime _lastLatestOpenTime;
        private IndicatorCachePayload? _lastComputed;

        /// <summary>Bumped every time a genuinely new (symbol, interval, candle set) gets computed - a
        /// background fetch captures the version it started for and discards its result if this has since
        /// moved on (symbol/interval switched, or a new candle closed) instead of writing a correction into
        /// a payload nobody's looking at anymore.</summary>
        private int _computationVersion;

        private readonly HashSet<string> _pendingLabels = [];
        private string? _vwapStatus;
        private string? _tradingViewStatus;

        public event Action<string?>? StatusChanged;
        public event Action? DataReady;

        public AppIndicatorDataProvider(KlineService klineService, AppConfiguration config, AppTradingViewChartIndicators tradingView)
        {
            _klineService = klineService;
            _config = config;
            _tradingView = tradingView;

            // Both are transient and live exactly as long as each other (one pair per chart page), so there
            // is no longer-lived publisher to unsubscribe from.
            _tradingView.DataReady += () => DataReady?.Invoke();
            _tradingView.StatusChanged += status =>
            {
                _tradingViewStatus = status;
                PublishStatus();
            };
        }

        public void SetVisibilityResolver(Func<string, bool> isVisible) => _tradingView.SetVisibilityResolver(isVisible);

        public async Task<IReadOnlyList<IndicatorSeries>> GetIndicatorsAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles)
        {
            var payload = await EnsureComputedAsync(symbol, interval, candles);
            var times = ToTimes(payload);

            var series = LineIndicators
                .Select(x => new IndicatorSeries(x.Key, x.DisplayName, x.Pane, x.ColorHex, Zip(times, x.Select(payload))))
                .ToList();

            series.Add(new IndicatorSeries("macdHist", "MACD Histogram", ChartPane.Macd, "#888888", Zip(times, payload.MacdHistogram), IsHistogram: true));

            // Read on every call rather than once in the constructor, so flipping the switch in
            // AppSettings.json only needs the chart page reopened, not a DI rebuild.
            if (_config.Features.TradingViewIndicators)
            {
                series.AddRange(await _tradingView.GetSeriesAsync(symbol, interval, candles));
            }

            return series;
        }

        public async Task<IReadOnlyList<CheckSeries>> GetChecksAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles)
        {
            var payload = await EnsureComputedAsync(symbol, interval, candles);
            var times = ToTimes(payload);

            return
            [
                new CheckSeries("RSI Range", ZipInt(times, payload.CheckRsiRange)),
                new CheckSeries("MACD Line Trend (blue)", ZipInt(times, payload.CheckMacdTrendLast10)),
                new CheckSeries("MACD Line Trend (blue) Direction Change", ZipInt(times, payload.CheckMacdTrendChangeDirection)),
                new CheckSeries("MACD Line Histogram Trend", ZipInt(times, payload.CheckMacdHistTrendLast10)),
            ];
        }

        public async Task<IReadOnlyList<ChartCandle>?> GetHeikinAshiAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles)
        {
            var payload = await EnsureComputedAsync(symbol, interval, candles);
            if (payload.OpenTimeUnix.Length == 0)
            {
                return null;
            }

            var result = new List<ChartCandle>(payload.OpenTimeUnix.Length);
            for (var i = 0; i < payload.OpenTimeUnix.Length; i++)
            {
                if (payload.HaOpen[i] is not { } open || payload.HaHigh[i] is not { } high ||
                    payload.HaLow[i] is not { } low || payload.HaClose[i] is not { } close)
                {
                    continue;
                }

                result.Add(new ChartCandle(FromUnixSeconds(payload.OpenTimeUnix[i]), (decimal)open, (decimal)high, (decimal)low, (decimal)close, candles[i].Volume));
            }

            return result.Count > 0 ? result : null;
        }

        private async Task<IndicatorCachePayload> EnsureComputedAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles)
        {
            if (candles.Count == 0)
            {
                return new IndicatorCachePayload();
            }

            // Both ends of the candle set are part of the key: 401 candles ending at 15:00 exist in 5m AND in 1h -
            // with only the last one compared, a 1h request got a payload computed from 5m candles (seen live).
            var earliestOpenTime = candles[0].OpenTime;
            var latestOpenTime = candles[^1].OpenTime;
            if (_lastComputed != null && _lastSymbol == symbol && _lastInterval == interval && _lastCandleCount == candles.Count &&
                _lastEarliestOpenTime == earliestOpenTime && _lastLatestOpenTime == latestOpenTime)
            {
                return _lastComputed;
            }

            var version = ++_computationVersion;
            var payload = Compute(candles);

            _lastSymbol = symbol;
            _lastInterval = interval;
            _lastCandleCount = candles.Count;
            _lastEarliestOpenTime = earliestOpenTime;
            _lastLatestOpenTime = latestOpenTime;
            _lastComputed = payload;

            // Fire-and-forget on purpose: candles and every indicator that doesn't need calendar-period
            // history are already computed and returned above (fast path unaffected). Whichever VWAP
            // variants need a baseline fetch are backfilled asynchronously - see the method's own comment.
            _ = EnsureBackgroundVwapAsync(symbol, interval, candles, payload, version);
            _ = EnsureBackgroundPocAsync(symbol, candles, payload, version);

            return payload;
        }

        private static IndicatorCachePayload Compute(IReadOnlyList<ChartCandle> candles)
        {
            var closes = candles.Select(x => (double)x.Close).ToArray();

            var (macdLine, macdSignal, macdHistogram) = IndicatorMath.Macd(closes);
            var (haOpen, haHigh, haLow, haClose) = IndicatorMath.HeikinAshi(candles);
            var (swingHigh, swingLow) = IndicatorMath.SwingAnchoredVwap(candles);
            var rsi14 = IndicatorMath.Rsi(closes, 14);

            var macdChecks = IndicatorChecks.MacdChecks(macdLine, macdHistogram);

            // Day/Week/Month VWAP: computed WITHOUT a baseline here, which is only correct for periods the
            // loaded window already reaches back far enough to cover on its own - EnsureBackgroundVwapAsync
            // checks that per period and overwrites these with a corrected (baseline-seeded) array once
            // ready wherever it isn't. Passing no baseline is deliberately the same as "assume the window
            // covers the period" rather than lying about it - GetVwapPeriodGap (called from
            // EnsureBackgroundVwapAsync) is the actual authority on whether that assumption holds.
            return new IndicatorCachePayload
            {
                OpenTimeUnix = candles.Select(x => ToUnixSeconds(x.OpenTime)).ToArray(),
                Dema20 = IndicatorMath.Dema(closes, 20),
                Dema50 = IndicatorMath.Dema(closes, 50),
                Rsi7 = IndicatorMath.Rsi(closes, 7),
                Rsi14 = rsi14,
                MacdLine = macdLine,
                MacdSignal = macdSignal,
                MacdHistogram = macdHistogram,
                HaOpen = haOpen,
                HaHigh = haHigh,
                HaLow = haLow,
                HaClose = haClose,
                VwapDay = IndicatorMath.PeriodicVwap(candles, IndicatorMath.VwapResetPeriod.Day),
                VwapWeek = IndicatorMath.PeriodicVwap(candles, IndicatorMath.VwapResetPeriod.Week),
                VwapMonth = IndicatorMath.PeriodicVwap(candles, IndicatorMath.VwapResetPeriod.Month),
                VwapAllTimeHigh = IndicatorMath.AllTimeHighAnchoredVwap(candles),
                VwapSwingHigh = swingHigh,
                VwapSwingLow = swingLow,
                PocDay = new double?[candles.Count],
                PocWeek = new double?[candles.Count],
                CheckRsiRange = IndicatorChecks.RsiValueInRange(rsi14),
                CheckMacdTrendLast10 = macdChecks.TrendLast10Candles,
                CheckMacdTrendChangeDirection = macdChecks.TrendChangeDirection,
                CheckMacdHistTrendLast10 = macdChecks.HistTrendLast10Candles,
            };
        }

        /// <summary>
        /// For each of Day/Week/Month: if the loaded window doesn't reach back to that period's real
        /// calendar start, the value Compute() put in the payload is a placeholder ("VWAP since window
        /// start", silently wrong) - clear it to all-null (hides that line rather than showing something
        /// misleading) and kick off a coarse ("1h") baseline fetch covering the missing gap. Once every
        /// pending fetch for this (symbol, interval, candle set) finishes, the corrected values are written
        /// into <paramref name="payload"/> in place and DataReady fires so TradingChartPage re-pulls and
        /// shows them - StatusChanged tracks what's still in flight in the meantime for the chart's status
        /// bar. Results are discarded if <paramref name="version"/> is no longer current (symbol/interval
        /// changed, or a newer candle close triggered a fresh Compute() before this finished).
        /// </summary>
        private async Task EnsureBackgroundVwapAsync(string symbol, TimeSpan interval, IReadOnlyList<ChartCandle> candles, IndicatorCachePayload payload, int version)
        {
            var windowStart = candles[0].OpenTime;
            var now = candles[^1].OpenTime;

            var pending = new List<(IndicatorMath.VwapResetPeriod Period, string Label, DateTime PeriodStart)>();
            foreach (var (period, label) in PeriodicVwapVariants)
            {
                var periodStart = IndicatorMath.GetPeriodStart(now, period);
                if (windowStart > periodStart)
                {
                    pending.Add((period, label, periodStart));
                    ClearVwap(payload, period);
                    SetPending(label, true);
                }
            }

            if (pending.Count == 0)
            {
                return;
            }

            var anyApplied = false;
            foreach (var (period, label, periodStart) in pending)
            {
                try
                {
                    var baseline = await GetVwapBaselineAsync(symbol, periodStart, windowStart);
                    if (version != _computationVersion)
                    {
                        return; // superseded mid-flight - nothing here is relevant anymore, stop entirely
                    }

                    SetVwap(payload, period, IndicatorMath.PeriodicVwap(candles, period, baseline));
                    anyApplied = true;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[AppIndicatorDataProvider] Background VWAP baseline fetch failed for {label}: {ex}");
                }
                finally
                {
                    SetPending(label, false);
                }
            }

            if (anyApplied && version == _computationVersion)
            {
                DataReady?.Invoke();
            }
        }

        /// <summary>Most 1h candles fetched for the POC lines (~60 days) - older candles of a long window get no POC.</summary>
        private const int PocMaxHours = 1440;

        /// <summary>
        /// DCA-20: POC of the previous UTC day and week at each candle, from 1h candles fetched in pages of 1000 (whatever
        /// the display interval). The bot computes its <c>poc(day|week)</c> from 1m candles - bins of the same width over a
        /// finer split, so the chart's line can be a bin or so off. Candles whose previous period isn't in the fetch keep
        /// no value.
        /// </summary>
        private async Task EnsureBackgroundPocAsync(string symbol, IReadOnlyList<ChartCandle> candles, IndicatorCachePayload payload, int version)
        {
            const string label = "POC";
            var now = candles[^1].OpenTime;
            var oldest = now.AddHours(-PocMaxHours);
            var from = IndicatorMath.GetPeriodStart(candles[0].OpenTime, IndicatorMath.VwapResetPeriod.Week).AddDays(-7);
            if (from < oldest)
            {
                from = IndicatorMath.GetPeriodStart(oldest, IndicatorMath.VwapResetPeriod.Week);
            }

            SetPending(label, true);
            try
            {
                var hours = new List<ApiKline>();
                var start = from;
                while (start <= now)
                {
                    ApiKline[] page = [];
                    await _klineService.GetKlinesAsync(
                        klines => { page = klines.Where(x => x.OpenTime >= start).OrderBy(x => x.OpenTime).ToArray(); return Task.CompletedTask; },
                        _ => Task.CompletedTask,
                        symbol,
                        "1h",
                        startTime: start,
                        limit: 1000);
                    if (version != _computationVersion)
                    {
                        return;
                    }

                    hours.AddRange(page);
                    if (page.Length < 1000)
                    {
                        break;
                    }

                    start = page[^1].OpenTime.AddHours(1);
                }

                if (hours.Count == 0)
                {
                    return;
                }

                var openTimes = hours.Select(k => k.OpenTime).ToArray();
                var high = hours.Select(k => (double)k.HighPrice).ToArray();
                var low = hours.Select(k => (double)k.LowPrice).ToArray();
                var close = hours.Select(k => (double)k.ClosePrice).ToArray();
                var volume = hours.Select(k => (double)k.Volume).ToArray();
                var at = candles.Select(c => c.OpenTime).ToArray();
                payload.PocDay = VolumeProfile.LastCompletedPeriodPoc(openTimes, high, low, close, volume, IndicatorMath.VwapResetPeriod.Day, at);
                payload.PocWeek = VolumeProfile.LastCompletedPeriodPoc(openTimes, high, low, close, volume, IndicatorMath.VwapResetPeriod.Week, at);
                DataReady?.Invoke();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AppIndicatorDataProvider] Background POC fetch failed: {ex}");
            }
            finally
            {
                SetPending(label, false);
            }
        }

        private static void ClearVwap(IndicatorCachePayload payload, IndicatorMath.VwapResetPeriod period)
        {
            var empty = new double?[payload.OpenTimeUnix.Length];
            SetVwap(payload, period, empty);
        }

        private static void SetVwap(IndicatorCachePayload payload, IndicatorMath.VwapResetPeriod period, double?[] values)
        {
            switch (period)
            {
                case IndicatorMath.VwapResetPeriod.Day: payload.VwapDay = values; break;
                case IndicatorMath.VwapResetPeriod.Week: payload.VwapWeek = values; break;
                case IndicatorMath.VwapResetPeriod.Month: payload.VwapMonth = values; break;
            }
        }

        private void SetPending(string label, bool pending)
        {
            if (pending)
            {
                _pendingLabels.Add(label);
            }
            else
            {
                _pendingLabels.Remove(label);
            }

            _vwapStatus = _pendingLabels.Count == 0 ? null : $"Lade Daten und berechne {string.Join(", ", _pendingLabels.OrderBy(x => x))}...";
            PublishStatus();
        }

        /// <summary>VWAP backfill and TradingView fetches run independently - one's "done" must not wipe out
        /// the other's still-running (or failed) status.</summary>
        private void PublishStatus()
        {
            var parts = new[] { _vwapStatus, _tradingViewStatus }.Where(x => !string.IsNullOrEmpty(x)).ToArray();
            StatusChanged?.Invoke(parts.Length == 0 ? null : string.Join(" | ", parts));
        }

        /// <summary>
        /// Sums typicalPrice*volume and volume over [periodStart, windowStart) from a coarse ("1h") fetch,
        /// independent of the chart's own display interval. 1000 hourly candles comfortably covers a full
        /// month in one request, so this is a single cheap extra REST call per (symbol, period).
        /// </summary>
        private async Task<(double PriceVolume, double Volume)?> GetVwapBaselineAsync(string symbol, DateTime periodStart, DateTime windowStart)
        {
            ApiKline[] fetched = [];
            await _klineService.GetKlinesAsync(
                klines => { fetched = klines.Where(x => x.OpenTime < windowStart).ToArray(); return Task.CompletedTask; },
                _ => Task.CompletedTask,
                symbol,
                "1h",
                startTime: periodStart,
                limit: 1000);

            if (fetched.Length == 0)
            {
                return null;
            }

            var priceVolume = 0.0;
            var volume = 0.0;
            foreach (var k in fetched)
            {
                var typicalPrice = ((double)k.HighPrice + (double)k.LowPrice + (double)k.ClosePrice) / 3.0;
                var vol = (double)k.Volume;
                priceVolume += typicalPrice * vol;
                volume += vol;
            }

            return (priceVolume, volume);
        }

        private static DateTime[] ToTimes(IndicatorCachePayload payload) => payload.OpenTimeUnix.Select(FromUnixSeconds).ToArray();

        private static IReadOnlyList<(DateTime Time, double? Value)> Zip(IReadOnlyList<DateTime> times, double?[] values) =>
            times.Select((t, i) => (t, values[i])).ToArray();

        private static IReadOnlyList<(DateTime Time, int Value)> ZipInt(IReadOnlyList<DateTime> times, int[] values) =>
            times.Select((t, i) => (t, values[i])).ToArray();

        private static long ToUnixSeconds(DateTime value) => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToUnixTimeSeconds();

        private static DateTime FromUnixSeconds(long value) => DateTimeOffset.FromUnixTimeSeconds(value).UtcDateTime;
    }
}
