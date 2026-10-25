#if DEBUG
using CryptoManager.Net.Charts.Abstractions;

namespace CoinMonsterMaui.Net.Services.ChartAdapters
{
    /// <summary>
    /// Debug-only test overlay for checking TradingChartPage's overlay rendering by eye (doc/Architeture/
    /// Feature DCA-Futures-Bot, P5) - switched on via <see cref="AppFeatures.ChartOverlayDemo"/>, compiled out of
    /// Release entirely. Draws, relative to the symbol's last 1h close: 3 price lines (one of them moving every
    /// few seconds, raised from a timer thread like a real source would), 3 labelled segments (A and B overlap,
    /// so they need two lanes; C follows A in A's lane) and 5 markers. Best viewed on 15m/1h/4h - times are
    /// relative to now in hours. Home.razor adds a small side panel for SelectSymbolAsync/RevealRangeAsync.
    /// Temporary: goes again once the DCA-bot page (P6) draws a real overlay.
    /// </summary>
    public sealed class DemoChartOverlaySource : IChartOverlaySource, IDisposable
    {
        private readonly IChartDataProvider _dataProvider;
        private readonly PeriodicTimer _timer = new(TimeSpan.FromSeconds(3));
        private string? _symbol;
        private decimal _lastClose;
        private int _tick;

        public DemoChartOverlaySource(IChartDataProvider dataProvider)
        {
            _dataProvider = dataProvider;
            _ = MoveLineAsync();
        }

        public ChartOverlay Current { get; private set; } = ChartOverlay.Empty;

        public event Action? Changed;

        public async Task SetSymbolAsync(string symbol)
        {
            _symbol = symbol;
            var candles = await _dataProvider.GetCandlesAsync(symbol, TimeSpan.FromHours(1), DateTime.UtcNow.AddDays(-2));
            if (_symbol != symbol || candles.Count == 0)
            {
                return;
            }

            _lastClose = candles[^1].Close;
            Publish();
        }

        private async Task MoveLineAsync()
        {
            while (await _timer.WaitForNextTickAsync())
            {
                _tick++;
                Publish();
            }
        }

        private void Publish()
        {
            if (_symbol == null || _lastClose <= 0)
            {
                return;
            }

            var p = _lastClose;
            var now = DateTime.UtcNow;
            var wobble = 1m + (_tick % 5 - 2) * 0.002m;

            Current = new ChartOverlay(
                [
                    new OverlayPriceLine("demo-tp", p * 1.03m, "#3DD68C", OverlayLineStyle.Dashed, "Demo TP", AxisLabel: true),
                    new OverlayPriceLine("demo-avg", p * wobble, "#F0B90B", OverlayLineStyle.Solid, $"Demo Avg (tick {_tick})", AxisLabel: true),
                    new OverlayPriceLine("demo-sl", p * 0.95m, "#F6465D", OverlayLineStyle.Dotted, "Demo SL", AxisLabel: false)
                ],
                [
                    new OverlaySegment("demo-seg-a", now.AddHours(-30), now.AddHours(-12), p * 0.98m, "#4FC3F7", OverlayLineStyle.Solid, "Segment A"),
                    new OverlaySegment("demo-seg-b", now.AddHours(-24), now.AddHours(-4), p * 1.01m, "#CE93D8", OverlayLineStyle.Solid, "Segment B"),
                    // Starts after A ends, so it shares A's lane - checks that no line connects A's end to C's start.
                    new OverlaySegment("demo-seg-c", now.AddHours(-10), now.AddHours(-6), p * 0.995m, "#FFB74D", OverlayLineStyle.Solid, "Segment C")
                ],
                [
                    new OverlayMarker(now.AddHours(-28), p * 0.98m, OverlayMarkerShape.ArrowUp, "#3DD68C", "Kauf"),
                    new OverlayMarker(now.AddHours(-20), p * 0.97m, OverlayMarkerShape.Circle, "#4FC3F7", "MO1"),
                    new OverlayMarker(now.AddHours(-14), p * 0.96m, OverlayMarkerShape.Square, "#4FC3F7", null),
                    new OverlayMarker(now.AddHours(-8), p * 1.01m, OverlayMarkerShape.ArrowDown, "#F6465D", "TP"),
                    new OverlayMarker(now.AddHours(-2), p, OverlayMarkerShape.Circle, "#F0B90B", _tick % 2 == 0 ? "gerade" : "ungerade")
                ])
            {
                Symbol = _symbol
            };

            Changed?.Invoke();
        }

        public void Dispose() => _timer.Dispose();
    }
}
#endif
