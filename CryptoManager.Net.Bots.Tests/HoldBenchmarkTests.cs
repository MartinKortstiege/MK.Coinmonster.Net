using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>
/// "Everything at the start and hold" next to the bot. TV-1 (100 USDT margin, 10x isolated) at 80 000:
/// floor(100 · 10 / 80 000, 0.001) = 0.012 BTC, taker fee 0.012 · 80 000 · 0.055 % = 0.528.
/// </summary>
public class HoldBenchmarkTests
{
    private static readonly BacktestSettings NoSlippage = new() { FundingMode = FundingMode.Off, SlippageBps = 0m };

    private static HoldBenchmark Run(DcaBotConfig config, CandleSeries candles, BacktestSettings? settings = null)
        => HoldBenchmark.Run(config, candles, null, TestData.BtcRules(), settings ?? NoSlippage);

    [Test]
    public void Long_BuysTheWholeMarginWithTheBotsLeverage_AndIsValuedAtTheLastPrice()
    {
        var result = Run(TestData.Tv1(), BacktestData.Candles((80000m, 80000m, 80000m, 80000m), (80000m, 88000m, 80000m, 88000m)));

        Assert.That(result.EntryTime, Is.EqualTo(BacktestData.T0));
        Assert.That(result.EntryPrice, Is.EqualTo(80000m));
        Assert.That(result.Quantity, Is.EqualTo(0.012m));
        Assert.That(result.Metrics.Fees, Is.EqualTo(0.528m));
        Assert.That(result.Metrics.NetProfit, Is.EqualTo(95.472m), "0.012 · (88 000 − 80 000) − 0.528, no exit fee");
        Assert.That(result.Metrics.NetProfitPct, Is.EqualTo(95.472m), "of the 100 USDT margin");
        Assert.That(result.Metrics.Liquidated, Is.False);
        Assert.That(result.LiquidatedAt, Is.Null);
        Assert.That(result.LiquidationPrice!.Value, Is.EqualTo(864m / 0.01194m), "(80 000 · 0.012 − 96) / (0.012 · (1 − 0.5 %))");
    }

    [Test]
    public void Drawdown_IncludesTheUnrealizedLossOnTheWayDown()
    {
        var result = Run(TestData.Tv1(), BacktestData.Candles(
            (80000m, 80000m, 80000m, 80000m),
            (80000m, 80000m, 76000m, 76000m),
            (76000m, 84000m, 76000m, 84000m)));

        Assert.That(result.Metrics.MaxDrawdownUsdt, Is.EqualTo(48.528m), "from the 100 USDT start: 0.528 fee + 0.012 · 4 000");
        Assert.That(result.Metrics.MaxDrawdownPct, Is.EqualTo(48.528m));
        Assert.That(result.Metrics.NetProfit, Is.EqualTo(47.472m), "0.012 · 4 000 − 0.528");
    }

    [Test]
    public void Isolated_IsLiquidated_AtTheBankruptcyPrice()
    {
        var result = Run(TestData.Tv1(), BacktestData.Candles(
            (80000m, 80000m, 80000m, 80000m),
            (80000m, 80000m, 70000m, 70000m),
            (70000m, 90000m, 70000m, 90000m)));

        Assert.That(result.Metrics.Liquidated, Is.True);
        Assert.That(result.LiquidatedAt, Is.EqualTo(BacktestData.T0.AddMinutes(1).AddSeconds(40)), "on the way down of the second candle (O→H→L→C: segment 2 ends at +40 s)");
        Assert.That(result.Metrics.NetProfit, Is.EqualTo(-96.528m), "the 96 position margin (bankruptcy 72 000) + the entry fee");
        Assert.That(result.Metrics.EndReason, Is.EqualTo(BacktestEndReason.BotStopped), "the recovery to 90 000 comes too late");
    }

    [Test]
    public void Cross_WithLargeAccountEquity_SurvivesTheSameCrash()
    {
        var result = Run(TestData.Tv1() with { MarginMode = MarginMode.Cross },
            BacktestData.Candles((80000m, 80000m, 80000m, 80000m), (80000m, 80000m, 70000m, 70000m), (70000m, 90000m, 70000m, 90000m)),
            NoSlippage with { AccountEquity = 10_000m });

        Assert.That(result.Metrics.Liquidated, Is.False);
        Assert.That(result.Metrics.NetProfit, Is.EqualTo(0.012m * 10000m - 0.528m));
    }

    [Test]
    public void Short_SellsAtTheStart_AndGainsWhenThePriceFalls()
    {
        var result = Run(TestData.Tv1(TradeDirection.Short), BacktestData.Candles((80000m, 80000m, 80000m, 80000m), (80000m, 80000m, 72000m, 72000m)));

        Assert.That(result.Quantity, Is.EqualTo(0.012m));
        Assert.That(result.Metrics.OpenPositionQuantity, Is.EqualTo(-0.012m));
        Assert.That(result.Metrics.NetProfit, Is.EqualTo(95.472m));
    }

    [Test]
    public void MarketOrder_PaysTheSlippage()
    {
        var result = Run(TestData.Tv1(), BacktestData.Candles((80000m, 80000m, 80000m, 80000m)), NoSlippage with { SlippageBps = 2m });

        Assert.That(result.EntryPrice, Is.EqualTo(80016m), "80 000 + 2 bps");
    }

    [Test]
    public void Benchmark_IsStoredWithTheResult_AndOldResultsHaveNone()
    {
        var candles = BacktestData.Synthetic(days: 2);
        var plain = BacktestRunner.Run(TestData.Tv1(), candles, null, TestData.BtcRules(), NoSlippage);
        var withBenchmark = plain with { Benchmark = HoldBenchmark.Run(TestData.Tv1(), candles, null, TestData.BtcRules(), NoSlippage) };

        var restored = BacktestResultSerializer.FromGzip(BacktestResultSerializer.ToGzip(withBenchmark));
        Assert.That(BacktestResultSerializer.Serialize(restored), Is.EqualTo(BacktestResultSerializer.Serialize(withBenchmark)));
        Assert.That(restored.Benchmark!.EquityCurve, Is.Not.Empty);

        Assert.That(BacktestResultSerializer.Deserialize(BacktestResultSerializer.Serialize(plain)).Benchmark, Is.Null, "runs stored before the benchmark");
    }

    [Test]
    public void TooLittleMargin_PlacesNoOrder()
    {
        var config = TestData.Tv1() with
        {
            BaseOrder = TestData.Tv1().BaseOrder with { Margin = 1m },
            Averaging = TestData.Tv1().Averaging with { Margin = 1m }
        };

        var result = Run(config, BacktestData.Candles((80000m, 80000m, 80000m, 80000m)));

        Assert.That(result.EntryTime, Is.Null);
        Assert.That(result.Quantity, Is.Zero);
        Assert.That(result.Metrics.NetProfit, Is.Zero);
    }
}
