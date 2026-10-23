using System.Diagnostics;
using System.Text.Json;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Tests;

internal static class BacktestData
{
    public static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static CandleSeries Candles(params (decimal Open, decimal High, decimal Low, decimal Close)[] candles)
        => CandleSeries.Create(candles.Select((c, i) => new Candle(T0.AddMinutes(i), c.Open, c.High, c.Low, c.Close, 1m)).ToList(),
            TimeSpan.FromMinutes(1));

    /// <summary>1m candles of a sine wave (amplitude ± <paramref name="amplitudePct"/>, period
    /// <paramref name="periodHours"/>) on a linear trend - every candle opens at the previous close (no gaps).</summary>
    public static CandleSeries Synthetic(int days, decimal basePrice = 50_000m, double trendPct = 5, double amplitudePct = 1.5, double periodHours = 6)
    {
        var count = days * 1440;
        decimal Price(int minute)
        {
            var trend = 1 + trendPct / 100 * minute / count;
            var wave = 1 + amplitudePct / 100 * Math.Sin(2 * Math.PI * minute / (periodHours * 60));
            return Math.Round(basePrice * (decimal)(trend * wave), 1);
        }

        var candles = new List<Candle>(count);
        var previous = Price(0);
        for (var i = 0; i < count; i++)
        {
            var next = Price(i + 1);
            candles.Add(new Candle(T0.AddMinutes(i), previous, Math.Max(previous, next) + 5m, Math.Min(previous, next) - 5m, next, 1m));
            previous = next;
        }

        return CandleSeries.Create(candles, TimeSpan.FromMinutes(1));
    }

    public static string Json(BacktestResult result) => JsonSerializer.Serialize(result, DcaBotStateSerializer.Options);
}

public class SimulatedVenueTests
{
    private static readonly DateTime At = BacktestData.T0;

    private static SimulatedVenue Venue(decimal slippageBps = 0m, decimal accountEquity = 1000m, decimal mmr = 0.01m)
        => new(TestData.BtcRules(maintenanceMarginRate: mmr), slippageBps, accountEquity);

    private static PlaceOrder Limit(string orderRef, OrderSide side, decimal price, decimal quantity, bool reduceOnly = false)
        => new(OrderRef.Parse(orderRef), side, OrderKind.Limit, price, quantity, reduceOnly);

    private static PlaceOrder Market(string orderRef, OrderSide side, decimal quantity)
        => new(OrderRef.Parse(orderRef), side, OrderKind.Market, null, quantity, false);

    private static List<BotEvent> Apply(SimulatedVenue venue, BotCommand command, decimal price)
    {
        var events = new List<BotEvent>();
        venue.Apply(command, At, price, events);
        return events;
    }

    private static List<BotEvent> Execute(SimulatedVenue venue, VenueTrigger trigger, bool gap, decimal segmentEnd)
    {
        var events = new List<BotEvent>();
        venue.Execute(trigger, At, gap, segmentEnd, events);
        return events;
    }

    [Test]
    public void MarketableLimit_FillsImmediatelyAsTaker_AtTheCurrentPrice()
    {
        var venue = Venue();
        var fill = (OrderFilled)Apply(venue, Limit("1-B0r0", OrderSide.Buy, 101m, 1m), 100m).Single();

        Assert.That(fill.AveragePrice, Is.EqualTo(100m));
        Assert.That(fill.IsMaker, Is.False);
        Assert.That(fill.CumulativeFee, Is.EqualTo(100m * 0.00055m));
        Assert.That(venue.Position, Is.EqualTo(1m));
    }

    [Test]
    public void LimitAtTheCurrentPrice_Rests_AndFillsAsMakerAtItsPrice()
    {
        var venue = Venue();
        Assert.That(Apply(venue, Limit("1-B0r0", OrderSide.Buy, 100m, 1m), 100m), Is.Empty);
        Assert.That(venue.TryFindTrigger(100m, 101m, out _), Is.False, "buy limits only fill on the way down");

        Assert.That(venue.TryFindTrigger(100m, 99m, out var trigger), Is.True);
        var fill = (OrderFilled)Execute(venue, trigger, gap: false, 99m).Single();

        Assert.That(fill.AveragePrice, Is.EqualTo(100m));
        Assert.That(fill.IsMaker, Is.True);
        Assert.That(fill.CumulativeFee, Is.EqualTo(100m * 0.0002m));
    }

    [Test]
    public void MarketOrders_PayAdverseSlippage()
    {
        var venue = Venue(slippageBps: 2m);

        Assert.That(((OrderFilled)Apply(venue, Market("1-B0r0", OrderSide.Buy, 1m), 100m).Single()).AveragePrice, Is.EqualTo(100.02m));
        Assert.That(((OrderFilled)Apply(venue, Market("1-C0r0", OrderSide.Sell, 1m), 100m).Single()).AveragePrice, Is.EqualTo(99.98m));
        Assert.That(venue.Position, Is.Zero);
        Assert.That(venue.RealizedGross, Is.EqualTo(-0.04m));
    }

    [Test]
    public void Gap_RestingLimitFillsAtItsPrice_StopFillsAtTheGapEnd()
    {
        var venue = Venue();
        Apply(venue, Limit("1-B0r0", OrderSide.Buy, 100m, 1m), 105m);

        // Previous close 105, next open 98: the resting buy limit is matched at its own price.
        Assert.That(venue.TryFindTrigger(105m, 98m, out var limit), Is.True);
        Assert.That(((OrderFilled)Execute(venue, limit, gap: true, 98m).Single()).AveragePrice, Is.EqualTo(100m));

        Apply(venue, new SetPositionStop(PositionStopKind.StopLoss, 99m), 100m);
        Assert.That(venue.TryFindTrigger(100m, 95m, out var stop), Is.True);
        Assert.That(stop.Kind, Is.EqualTo(VenueTriggerKind.StopLoss));
        var stopped = (PositionChangedExternally)Execute(venue, stop, gap: true, 95m).Single();
        Assert.That(stopped.ExitPrice, Is.EqualTo(95m), "a stop jumped over by a gap fills at the first price after the jump");
        Assert.That(stopped.Reason, Is.EqualTo(ExternalChangeReason.StopLoss));
        Assert.That(stopped.Fee, Is.EqualTo(95m * 0.00055m));
    }

    [Test]
    public void StopInsideTheCandle_FillsAtTheStopPriceWithSlippage()
    {
        var venue = Venue(slippageBps: 10m);
        Apply(venue, Market("1-B0r0", OrderSide.Buy, 1m), 100m);
        Apply(venue, new SetPositionStop(PositionStopKind.StopLoss, 95m), 100m);

        Assert.That(venue.TryFindTrigger(100m, 90m, out var stop), Is.True);
        var stopped = (PositionChangedExternally)Execute(venue, stop, gap: false, 90m).Single();

        Assert.That(stopped.ExitPrice, Is.EqualTo(95m * 0.999m));
    }

    [TestCase(OrderSide.Buy, -0.01)]
    [TestCase(OrderSide.Sell, 0.01)]
    public void Funding_LongsPayShortsReceive_OnAPositiveRate(OrderSide side, decimal expected)
    {
        var venue = Venue();
        Apply(venue, Market("1-B0r0", side, 1m), 100m);

        var events = new List<BotEvent>();
        venue.ApplyFunding(At, 0.0001m, 100m, events);

        Assert.That(((FundingApplied)events.Single()).Amount, Is.EqualTo(expected));
        Assert.That(venue.Funding, Is.EqualTo(expected));
    }

    [Test]
    public void Liquidation_IsolatedUsesThePositionMargin_CrossTheWallet()
    {
        var isolated = Venue(accountEquity: 50m);
        Apply(isolated, new EnsureMarketSetup(10m, MarginMode.Isolated, true), 100m);
        Apply(isolated, Market("1-B0r0", OrderSide.Buy, 1m), 100m);

        // (100 − 10) / (1 − 0.01)
        Assert.That(isolated.LiquidationPrice, Is.EqualTo(90m / 0.99m));
        Assert.That(isolated.TryFindTrigger(100m, 85m, out var trigger), Is.True);
        Assert.That(trigger.Kind, Is.EqualTo(VenueTriggerKind.Liquidation));

        var liquidated = (PositionChangedExternally)Execute(isolated, trigger, gap: false, 85m).Single();
        Assert.That(liquidated.Reason, Is.EqualTo(ExternalChangeReason.Liquidation));
        Assert.That(liquidated.ExitPrice, Is.EqualTo(90m), "bankruptcy price: 100 − 10 / 1");
        Assert.That(isolated.RealizedGross, Is.EqualTo(-10m), "the whole isolated margin is lost");
        Assert.That(isolated.Liquidated, Is.True);

        var cross = Venue(accountEquity: 50m);
        Apply(cross, new EnsureMarketSetup(10m, MarginMode.Cross, true), 100m);
        Apply(cross, Market("1-B0r0", OrderSide.Buy, 1m), 100m);
        Assert.That(cross.LiquidationPrice, Is.EqualTo((100m - cross.WalletBalance) / 0.99m));
        Assert.That(cross.TryFindTrigger(100m, 85m, out _), Is.False, "the wallet backs the position much further");
    }

    [Test]
    public void ReduceOnlyOrders_AreCancelledWhenThePositionIsGone()
    {
        var venue = Venue();
        Apply(venue, Market("1-B0r0", OrderSide.Buy, 1m), 100m);
        Apply(venue, Limit("1-T0r0", OrderSide.Sell, 110m, 1m, reduceOnly: true), 100m);
        Apply(venue, new SetPositionStop(PositionStopKind.StopLoss, 95m), 100m);

        venue.TryFindTrigger(100m, 90m, out var stop);
        var events = Execute(venue, stop, gap: false, 90m);

        Assert.That(events[0], Is.InstanceOf<PositionChangedExternally>(), "the position change comes first");
        Assert.That(events[1], Is.EqualTo(new OrderCanceled(At, OrderRef.Parse("1-T0r0"))));
        Assert.That(Apply(venue, Limit("2-T0r0", OrderSide.Sell, 110m, 1m, reduceOnly: true), 100m).Single(), Is.InstanceOf<OrderRejected>());
    }
}

public class BacktestRunnerTests
{
    private static BacktestResult Run(DcaBotConfig config, CandleSeries candles, BacktestSettings? settings = null, SymbolTradingRules? rules = null)
        => BacktestRunner.Run(config, candles, null, rules ?? TestData.BtcRules(), settings ?? new BacktestSettings { FundingMode = FundingMode.Off });

    [Test]
    public void S3_WithOneActiveSlot_TheNextAveragingOrderFillsInTheSameSegment()
    {
        var config = TestData.Tv1() with { Averaging = TestData.Tv1().Averaging with { MaxActive = 1 } };

        var result = Run(config, BacktestData.Candles((80000m, 80000m, 77000m, 77000m)));

        Assert.That(result.Fills.Select(f => f.OrderRef?.ToString()), Is.EqualTo(new[] { "1-B0r0", "1-M1r0", "1-M2r0" }),
            "MO 2 is only placed after MO 1 filled - and still fills on the same way down");
        Assert.That(result.Fills.Select(f => f.Price), Is.EqualTo(new[] { 80000m, 78800m, 77360m }));
        Assert.That(result.Fills.All(f => f.IsMaker), Is.True);
        Assert.That(result.Metrics.OpenPositionQuantity, Is.EqualTo(0.008m));
        Assert.That(result.Metrics.OpenPositionAveragePrice, Is.EqualTo(78710m));
    }

    [Test]
    public void S4_TakeProfitAndAveragingOrderInOneCandle_AreCountedAsAmbiguous_AndTheModelDecides()
    {
        var candles = BacktestData.Candles(
            (80000m, 80000m, 79990m, 80000m),  // base fills at 80 000
            (80000m, 81000m, 78000m, 80000m)); // reaches TP (80 800) AND MO 1 (78 800)

        var tradingView = Run(TestData.Tv1(), candles);
        var pessimistic = Run(TestData.Tv1(), candles, new BacktestSettings { FundingMode = FundingMode.Off, IntrabarModel = IntrabarModel.Pessimistic });

        // TradingView: high closer to open -> up first: TP before MO 1; the next cycle then averages down.
        Assert.That(tradingView.Cycles.Single().AveragingOrdersFilled, Is.Zero);
        Assert.That(tradingView.Metrics.AmbiguousCandles, Is.EqualTo(1));
        // Pessimistic for a long: low first: MO 1 fills, then the moved TP (80 315.2).
        Assert.That(pessimistic.Cycles.Single().AveragingOrdersFilled, Is.EqualTo(1));
        Assert.That(pessimistic.Fills.Single(f => f.OrderRef?.ToString() == "1-T0r1").Price, Is.EqualTo(80315.2m));
        Assert.That(pessimistic.Metrics.AmbiguousCandles, Is.EqualTo(1));
        Assert.That(tradingView.Notices.Any(n => n.Contains("Intrabar-Modell")), Is.True);
    }

    [Test]
    public void Liquidation_StopsTheRun_IsolatedYes_CrossWithLargeEquityNo()
    {
        var config = TestData.Tv1() with { Leverage = 50m, StopLoss = TestData.Tv1().StopLoss with { Enabled = false } };
        var crash = BacktestData.Candles((80000m, 80000m, 79990m, 80000m), (80000m, 80000m, 60000m, 60000m), (60000m, 60100m, 59900m, 60000m));

        var isolated = Run(config, crash);
        Assert.That(isolated.Metrics.Liquidated, Is.True);
        Assert.That(isolated.Metrics.EndReason, Is.EqualTo(BacktestEndReason.BotStopped));
        Assert.That(isolated.Metrics.StopReason, Is.EqualTo(BotStopReason.Liquidation));
        Assert.That(isolated.Cycles.Single().Reason, Is.EqualTo(CloseReason.Liquidation));
        Assert.That(isolated.Fills.Last().Kind, Is.EqualTo(BacktestFillKind.Liquidation));
        Assert.That(DefaultBacktestScorer.Instance.Score(isolated.Metrics), Is.EqualTo(DefaultBacktestScorer.LiquidationScore));

        var cross = Run(config with { MarginMode = MarginMode.Cross }, crash,
            new BacktestSettings { FundingMode = FundingMode.Off, AccountEquity = 1_000_000m });
        Assert.That(cross.Metrics.Liquidated, Is.False);
        Assert.That(cross.Metrics.EndReason, Is.EqualTo(BacktestEndReason.EndOfData));
        Assert.That(cross.Metrics.OpenPositionQuantity, Is.GreaterThan(0));
    }

    [Test]
    public void TwoRuns_GiveBitIdenticalResults()
    {
        var candles = BacktestData.Synthetic(days: 3);
        var settings = new BacktestSettings { FundingMode = FundingMode.Constant };

        var first = BacktestData.Json(BacktestRunner.Run(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"), candles, null, TestData.BtcRules(), settings));
        var second = BacktestData.Json(BacktestRunner.Run(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"), candles, null, TestData.BtcRules(), settings));

        Assert.That(second, Is.EqualTo(first));
    }

    [Test]
    public void EightParallelRuns_OnOneSeries_AgreeExactly()
    {
        var candles = BacktestData.Synthetic(days: 3);
        var results = new string[8];

        Parallel.For(0, results.Length, i =>
            results[i] = BacktestData.Json(BacktestRunner.Run(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"), candles, null, TestData.BtcRules(),
                new BacktestSettings { FundingMode = FundingMode.Off })));

        Assert.That(results.Distinct().Count(), Is.EqualTo(1));
    }

    /// <summary>
    /// End-to-end: 30 days of a ±1.5 % sine (6 h period) on a +5 % trend, default config (margin 100, 10x, 5 MOs at
    /// 1.5 % steps, TP 1 %), constant funding. Hand plausibility (verified against the fill list): after each TP the
    /// next base order buys near the wave TOP, MO 1 (−1.5 %) fills in the trough, so the average sits ≈ 0.6 % below
    /// that top and the TP (+1 %) needs a peak ≈ 0.4 % HIGHER than the previous one. The trend lifts each 6-h peak by
    /// only 5 % / 120 ≈ 0.04 % → one cycle about every 10 swings (~2.5 days) → about 12 cycles in 30 days, depth 1,
    /// every one profitable (no stop loss).
    /// </summary>
    [Test]
    public void Synthetic30Days_EndToEnd_PlausibleAndConsistent()
    {
        var candles = BacktestData.Synthetic(days: 30);
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT");
        var result = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), new BacktestSettings { FundingMode = FundingMode.Constant });
        var m = result.Metrics;

        Assert.That(m.Candles, Is.EqualTo(30 * 1440));
        Assert.That(m.Cycles, Is.InRange(8, 16));
        Assert.That(result.Cycles.Skip(1).Select(c => c.AveragingOrdersFilled), Is.All.EqualTo(1), "base near the top, MO 1 in the trough");
        Assert.That(result.Cycles.Select(c => c.Reason), Is.All.EqualTo(CloseReason.TakeProfit));
        Assert.That(m.WinRatePct, Is.EqualTo(100m));
        Assert.That(result.Cycles.All(c => c.NetPnl > 0), Is.True);
        Assert.That(m.NetProfit, Is.GreaterThan(0));
        Assert.That(m.MaxAveragingDepth, Is.LessThanOrEqualTo(2));
        Assert.That(m.AveragingDepthHistogram.Sum(), Is.EqualTo(m.Cycles));
        Assert.That(m.MaxDrawdownPct, Is.InRange(0m, 20m));
        Assert.That(m.Liquidated, Is.False);
        Assert.That(m.Funding, Is.LessThan(0), "a long pays positive funding");
        Assert.That(m.TimeInMarketPct, Is.InRange(1m, 100m));
        Assert.That(m.AnnualizedPct, Is.Not.Null);
        Assert.That(result.EquityCurve, Has.Count.EqualTo(30 * 24 + 1), "hourly buckets incl. the start");
        Assert.That(result.Info.ConfigHash, Is.EqualTo(DcaConfigSchema.ComputeHash(config)));
        Assert.That(result.Info.EngineVersion, Is.EqualTo(DcaEngine.EngineVersion));

        // Accounting identities between venue, cycles and equity (tolerance: decimal rounds at the 28th digit when
        // the capital is added and subtracted again).
        Assert.That(m.NetProfit, Is.EqualTo(m.RealizedGross - m.Fees + m.Funding + m.OpenPositionUnrealized).Within(1e-12m));
        Assert.That(m.FinalEquity, Is.EqualTo(m.InitialCapital + m.NetProfit).Within(1e-12m));
        var closedGross = result.Cycles.Sum(c => c.RealizedGross);
        Assert.That(closedGross, Is.EqualTo(m.RealizedGross).Within(1e-12m), "no partial exits in the open cycle");
        var expectedFills = result.Cycles.Sum(c => 2 + c.AveragingOrdersFilled);
        Assert.That(result.Fills.Count - expectedFills, Is.InRange(0, 1 + 5), "plus the open cycle's entry fills");

        TestContext.Out.WriteLine($"Cycles {m.Cycles}, net {m.NetProfit:0.00} USDT ({m.NetProfitPct:0.0} %), fees {m.Fees:0.00}, funding {m.Funding:0.00}, " +
                                  $"max DD {m.MaxDrawdownPct:0.00} %, depth histogram [{string.Join(",", m.AveragingDepthHistogram)}], " +
                                  $"ambiguous {m.AmbiguousCandles}, in market {m.TimeInMarketPct:0.0} %");
    }

    [Test]
    public void HistoricalFunding_WithoutData_IsReportedAndSkipped()
    {
        var result = BacktestRunner.Run(TestData.Tv1(), BacktestData.Candles((80000m, 80000m, 79990m, 80000m)), null, TestData.BtcRules(),
            new BacktestSettings { FundingMode = FundingMode.Historical });

        Assert.That(result.Notices, Has.Some.Contains("Funding nicht verfügbar"));
        Assert.That(result.Metrics.Funding, Is.Zero);
    }

    [Test]
    public void HistoricalFunding_IsSettledAtItsTime()
    {
        var candles = BacktestData.Candles((80000m, 80000m, 79990m, 80000m), (80000m, 80010m, 79995m, 80000m), (80000m, 80010m, 79995m, 80000m));
        var funding = new[] { new FundingPoint(BacktestData.T0.AddMinutes(2), 0.0001m) };

        var result = BacktestRunner.Run(TestData.Tv1(), candles, funding, TestData.BtcRules(), new BacktestSettings { FundingMode = FundingMode.Historical });

        // 0.003 BTC long × 80 000 × 0.01 % = 0.024 paid.
        Assert.That(result.Metrics.Funding, Is.EqualTo(-0.024m));
        Assert.That(result.Info.DataFingerprint, Is.Not.EqualTo(DataFingerprint.Compute(candles)), "used funding is part of the fingerprint");
    }

    [Test]
    public void FeeOverrides_ReachEngineAndVenue()
    {
        var result = Run(TestData.Tv1(), BacktestData.Candles((80000m, 80000m, 79990m, 80000m)),
            new BacktestSettings { FundingMode = FundingMode.Off, MakerFeeRate = 0.0001m });

        Assert.That(result.Fills.Single().Fee, Is.EqualTo(240m * 0.0001m));
        Assert.That(result.Info.Rules.MakerFeeRate, Is.EqualTo(0.0001m));
    }

    [Test]
    public void ProgressAndCancellation()
    {
        var candles = BacktestData.Synthetic(days: 10);
        var reports = new List<double>();
        BacktestRunner.Run(TestData.Tv1(), candles, null, TestData.BtcRules(), new BacktestSettings { FundingMode = FundingMode.Off },
            progress: new SyncProgress(reports.Add));
        Assert.That(reports.First(), Is.Zero);
        Assert.That(reports.Last(), Is.EqualTo(1d));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => BacktestRunner.Run(TestData.Tv1(), candles, null, TestData.BtcRules(),
            new BacktestSettings(), ct: cancelled.Token));
    }

    [Test]
    public void NoCandles_GivesAnEmptyResultWithNotice()
    {
        var result = Run(TestData.Tv1(), CandleSeries.Empty(TimeSpan.FromMinutes(1)));

        Assert.That(result.Metrics.Candles, Is.Zero);
        Assert.That(result.Notices, Has.Some.Contains("Keine Kursdaten"));
    }

    [Test, Explicit("Benchmark - run manually, prints timings")]
    public void Benchmark_30And365Days()
    {
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT");
        var settings = new BacktestSettings { FundingMode = FundingMode.Constant };
        BacktestRunner.Run(config, BacktestData.Synthetic(days: 2), null, TestData.BtcRules(), settings); // warm-up

        foreach (var days in new[] { 30, 365 })
        {
            var candles = BacktestData.Synthetic(days);
            var watch = Stopwatch.StartNew();
            var result = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), settings);
            watch.Stop();
            TestContext.Out.WriteLine($"{days} days ({candles.Count} candles): {watch.Elapsed.TotalMilliseconds:0} ms, {result.Metrics.Cycles} cycles, {result.Fills.Count} fills");
            Assert.That(watch.Elapsed, Is.LessThan(days == 30 ? TimeSpan.FromSeconds(0.5) : TimeSpan.FromSeconds(5)));
        }
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

public class BacktestBuildingBlockTests
{
    [Test]
    public void EquityTracker_MaxDrawdownFromAConstructedSequence()
    {
        var tracker = new EquityTracker(100m, TimeSpan.FromHours(1));
        var t = BacktestData.T0;
        foreach (var (minute, equity) in new[] { (1, 120m), (2, 90m), (3, 130m), (4, 100m) })
        {
            tracker.Add(t.AddMinutes(minute), equity);
        }

        Assert.That(tracker.MaxDrawdownPct, Is.EqualTo(25m), "120 -> 90");
        Assert.That(tracker.MaxDrawdownUsdt, Is.EqualTo(30m), "120 -> 90 and 130 -> 100 are both 30");
        Assert.That(tracker.Complete(), Is.EqualTo(new[] { new EquityPoint(t, 100m, 90m, 130m) }));

        tracker.Add(t.AddHours(1), 140m);
        Assert.That(tracker.Complete().Select(p => p.Time), Is.EqualTo(new[] { t, t.AddHours(1) }));
    }

    [Test]
    public void IntrabarPath_Models()
    {
        Assert.That(IntrabarPath.Create(100m, 101m, 95m, 98m, IntrabarModel.TradingView, 0), Is.EqualTo(new IntrabarPath(100m, 101m, 95m, 98m)),
            "high closer to the open -> high first");
        Assert.That(IntrabarPath.Create(100m, 105m, 99m, 98m, IntrabarModel.TradingView, 0), Is.EqualTo(new IntrabarPath(100m, 99m, 105m, 98m)));
        Assert.That(IntrabarPath.Create(100m, 101m, 95m, 98m, IntrabarModel.Pessimistic, 1), Is.EqualTo(new IntrabarPath(100m, 95m, 101m, 98m)),
            "long: the low hurts first");
        Assert.That(IntrabarPath.Create(100m, 105m, 99m, 98m, IntrabarModel.Pessimistic, -1), Is.EqualTo(new IntrabarPath(100m, 105m, 99m, 98m)),
            "short: the high hurts first");
    }

    [Test]
    public void DataFingerprint_IsStable_ScaleInsensitive_AndDetectsChanges()
    {
        var a = BacktestData.Candles((100m, 101m, 99m, 100.5m));
        var sameValues = BacktestData.Candles((100.00m, 101.0m, 99m, 100.50m));
        var changed = BacktestData.Candles((100m, 101m, 99m, 100.6m));

        Assert.That(DataFingerprint.Compute(a), Is.EqualTo(DataFingerprint.Compute(sameValues)));
        Assert.That(DataFingerprint.Compute(a), Is.Not.EqualTo(DataFingerprint.Compute(changed)));
        Assert.That(DataFingerprint.Compute(a), Has.Length.EqualTo(64));
    }

    [Test]
    public void DefaultScorer_RewardsReturn_PunishesDrawdown_AndRanksLiquidationLast()
    {
        var scorer = DefaultBacktestScorer.Instance;
        BacktestMetrics M(decimal roi, decimal drawdown, bool liquidated = false)
            => new() { From = default, To = default, NetProfitPct = roi, MaxDrawdownPct = drawdown, Liquidated = liquidated };

        Assert.That(scorer.Score(M(20m, 10m)), Is.EqualTo(18m));
        Assert.That(scorer.Score(M(-20m, 10m)), Is.EqualTo(-22m));
        Assert.That(scorer.Score(M(-20m, 50m)), Is.LessThan(scorer.Score(M(-20m, 10m))), "more drawdown is worse - also on a loss");
        Assert.That(scorer.Score(M(50m, 5m, liquidated: true)), Is.EqualTo(-1000m));
        Assert.That(scorer.Version, Is.EqualTo("1.0"));
    }
}
