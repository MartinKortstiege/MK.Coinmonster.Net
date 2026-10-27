using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Gates;

namespace CryptoManager.Net.Bots.Indicators.Tests;

/// <summary>I2 end to end: configuration → required features → provider over history + period → backtest.</summary>
public class EntryConditionBacktestTests
{
    private static readonly BacktestSettings Settings = new() { FundingMode = FundingMode.Off };

    private static SymbolTradingRules Rules() => new(TickSize: 0.1m, QtyStep: 0.001m, MinQty: 0.001m, MinNotional: 5m, MaxLeverage: 100m,
        MaintenanceMarginRate: 0.005m, MakerFeeRate: 0.0002m, TakerFeeRate: 0.00055m);

    private static (BacktestResult Result, IndicatorMarketContextProvider Provider) Run(DcaBotConfig config, CandleSeries history, DateTime periodStart)
    {
        var provider = new IndicatorMarketContextProvider(history, IndicatorGates.RequiredFeatures(config));
        return (BacktestRunner.Run(config, Minutes.From(history, periodStart), null, Rules(), Settings, provider), provider);
    }

    private static DateTime Minute(DateTime time) => new(time.Ticks - time.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc);

    [Test]
    public void EveryCycle_StartsWhileRsiIsBelow35()
    {
        var rsi = FeatureDefinition.Parse("rsi(14)@1m");
        var gate = new IndicatorThresholdSpec(rsi, ComparisonOperator.LessThan, 35m);
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with
        {
            Risk = new RiskSettings { PumpDump = new PumpDumpSettings { Enabled = false } },
            EntryGates = [gate.ToDefinition()]
        };
        var history = Minutes.RandomWalk(4 * 1440, seed: 11);
        var periodStart = Minutes.T0.AddDays(1);

        var (result, provider) = Run(config, history, periodStart);
        var free = BacktestRunner.Run(config with { EntryGates = [] }, Minutes.From(history, periodStart), null, Rules(), Settings);

        Assert.That(result.Cycles, Has.Count.GreaterThanOrEqualTo(2));
        foreach (var cycle in result.Cycles)
        {
            // The last close at or before the start told the engine RSI < 35.
            Assert.That(provider.GetContext(Minute(cycle.StartedAt))!.Features[rsi.Name], Is.LessThan(35), $"cycle {cycle.Number} at {cycle.StartedAt:o}");
        }

        var blocks = result.Metrics.GateBlocks!.Single();
        Assert.That(blocks.Gate, Is.EqualTo("rsi(14)@1m < 35"));
        Assert.That(blocks.BlockedTime, Is.GreaterThan(TimeSpan.Zero));
        // Without the condition the first cycle starts right away; with it, only once RSI fell below 35.
        Assert.That(free.Cycles[0].StartedAt, Is.EqualTo(periodStart));
        Assert.That(result.Cycles[0].StartedAt, Is.GreaterThan(periodStart));
        Assert.That(result.Info.MarketContextIdentity, Is.EqualTo(provider.Identity));
    }

    [Test]
    public void ACrossCondition_ReadsItsLaggedValues()
    {
        var line = FeatureDefinition.Parse("macd(12,26,9).line@5m");
        var signal = FeatureDefinition.Parse("macd(12,26,9).signal@5m");
        var gate = new IndicatorCrossSpec(line, Side.Above, signal, null, 2);
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with
        {
            Risk = new RiskSettings { PumpDump = new PumpDumpSettings { Enabled = false } },
            EntryGates = [gate.ToDefinition()]
        };
        Assert.That(IndicatorGates.RequiredFeatures(config).Select(f => f.Name), Is.EquivalentTo(new[]
        {
            "macd(12,26,9).line@5m", "macd(12,26,9).line@5m[1]", "macd(12,26,9).line@5m[2]",
            "macd(12,26,9).signal@5m", "macd(12,26,9).signal@5m[1]", "macd(12,26,9).signal@5m[2]"
        }));

        var history = Minutes.RandomWalk(4 * 1440, seed: 5);
        var (result, provider) = Run(config, history, Minutes.T0.AddDays(1));

        Assert.That(result.Cycles, Is.Not.Empty);
        foreach (var cycle in result.Cycles)
        {
            var features = provider.GetContext(Minute(cycle.StartedAt))!.Features;
            Assert.That(features[line.Name], Is.GreaterThan(features[signal.Name]), "line above signal at the start");
            var crossed = Enumerable.Range(0, 2).Any(j => features[line.WithLag(j).Name] > features[signal.WithLag(j).Name]
                                                           && features[line.WithLag(j + 1).Name] <= features[signal.WithLag(j + 1).Name]);
            Assert.That(crossed, Is.True, $"crossed within the last 2 candles before {cycle.StartedAt:o}");
        }
    }

    [TestCase(AveragingConditionMode.PlaceWhileTrue)]
    [TestCase(AveragingConditionMode.MarketAfterLevel)]
    public void AveragingCondition_FillsMOsOnlyWhileRsiIsBelow35(AveragingConditionMode mode)
    {
        // I3 end to end: the averaging condition's feature is computed like an entry condition's.
        var rsi = FeatureDefinition.Parse("rsi(14)@1m");
        var plain = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with { Risk = new RiskSettings { PumpDump = new PumpDumpSettings { Enabled = false } } };
        var config = plain with
        {
            Averaging = plain.Averaging with
            {
                Condition = new AveragingCondition { Mode = mode, Gate = new IndicatorThresholdSpec(rsi, ComparisonOperator.LessThan, 35m).ToDefinition() }
            }
        };
        Assert.That(IndicatorGates.RequiredFeatures(config).Select(f => f.Name), Is.EqualTo(new[] { rsi.Name }));

        var history = Minutes.RandomWalk(4 * 1440, seed: 11);
        var periodStart = Minutes.T0.AddDays(1);
        var (result, provider) = Run(config, history, periodStart);
        var free = BacktestRunner.Run(plain, Minutes.From(history, periodStart), null, Rules(), Settings);

        var fills = result.Fills.Where(f => f.OrderRef?.Role == OrderRole.Averaging).ToList();
        Assert.That(fills, Is.Not.Empty);
        foreach (var fill in fills)
        {
            // A resting limit was on the book since the last close before its fill; a taker fill happened at the close that decided it.
            var decidedAt = fill.IsMaker ? Minute(fill.Time.AddTicks(-1)) : fill.Time;
            Assert.That(provider.GetContext(decidedAt)!.Features[rsi.Name], Is.LessThan(35), $"{fill.OrderRef} at {fill.Time:o}");
        }

        Assert.That(fills.All(f => !f.IsMaker), Is.EqualTo(mode == AveragingConditionMode.MarketAfterLevel));
        // Market mode only holds back a level whose close comes with RSI ≥ 35 - rare on the falling 1m candles that reach it.
        Assert.That(result.Metrics.HeldBackAveragingOrders, mode == AveragingConditionMode.PlaceWhileTrue ? Is.GreaterThan(0) : Is.Not.Null);
        Assert.That(free.Metrics.HeldBackAveragingOrders, Is.Null);
    }

    [Test]
    public void ALaggedValue_IsTheValueKCandlesEarlier()
    {
        var history = Minutes.RandomWalk(20 * 1440, seed: 3);
        var rsi = FeatureDefinition.Parse("rsi(14)@1h");
        var provider = new IndicatorMarketContextProvider(history, [rsi, rsi.WithLag(1), rsi.WithLag(3)]);
        var t = Minutes.T0.AddDays(15).AddMinutes(37);

        var now = provider.GetContext(t)!.Features;
        Assert.That(now[rsi.WithLag(1).Name], Is.EqualTo(provider.GetContext(t.AddHours(-1))!.Features[rsi.Name]));
        Assert.That(now[rsi.WithLag(3).Name], Is.EqualTo(provider.GetContext(t.AddHours(-3))!.Features[rsi.Name]));
        Assert.That(rsi.WithLag(3).WarmupCandles, Is.EqualTo(283));
        Assert.That(provider.AvailableFrom(rsi.WithLag(3)), Is.EqualTo(provider.AvailableFrom(rsi)!.Value.AddHours(3)));
    }
}
