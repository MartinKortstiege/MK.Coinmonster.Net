using System.Text.Json;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>
/// D3: the liquidation is checked on the mark price. TV-1 (100 USDT, 10x isolated) holds 0.012 BTC from 80 000 -
/// liquidation estimated at 72 361.8, bankruptcy price 72 000 (see <see cref="HoldBenchmarkTests"/>).
/// </summary>
public class MarkPriceLiquidationTests
{
    private static readonly BacktestSettings LastPrice = new() { FundingMode = FundingMode.Off, SlippageBps = 0m };
    private static readonly BacktestSettings MarkPrice = LastPrice with { LiquidationTrigger = LiquidationTrigger.MarkPrice };

    private static HoldBenchmark Hold(CandleSeries candles, BacktestSettings settings, CandleSeries? marks = null)
        => HoldBenchmark.Run(TestData.Tv1(), candles, null, TestData.BtcRules(), settings, markPrices: marks);

    [Test]
    public void WickOfTheLastPriceAlone_DoesNotLiquidate()
    {
        var candles = BacktestData.Candles((80000m, 80000m, 80000m, 80000m), (80000m, 80000m, 70000m, 79000m), (79000m, 79500m, 78500m, 79000m));
        var marks = BacktestData.Candles((80000m, 80000m, 80000m, 80000m), (80000m, 80000m, 79000m, 79000m), (79000m, 79500m, 78500m, 79000m));

        Assert.That(Hold(candles, LastPrice).Metrics.Liquidated, Is.True, "the last price touches 70 000");
        var mark = Hold(candles, MarkPrice, marks);
        Assert.That(mark.Metrics.Liquidated, Is.False, "the mark price only reaches 79 000");
        Assert.That(mark.Metrics.MinLiquidationDistancePct!.Value, Is.EqualTo((78500m - 864m / 0.01194m) / 78500m * 100).Within(0.0001m),
            "distance measured from the mark price's lowest point (third candle), not from the last price's 70 000");
        Assert.That(mark.Metrics.MaxDrawdownPct, Is.EqualTo(18.528m),
            "the position is valued at the mark price like on the exchange: 0.012 · (80 000 − 78 500) + 0.528 fee - at 70 000 it would be 120.5 %");
    }

    [Test]
    public void MarkPriceReachingTheLiquidation_LiquidatesAtTheBankruptcyPrice_AlsoWhenTheLastPriceStaysAbove()
    {
        var candles = BacktestData.Candles((80000m, 80000m, 80000m, 80000m), (80000m, 80000m, 75000m, 75000m), (75000m, 90000m, 75000m, 90000m));
        var marks = BacktestData.Candles((80000m, 80000m, 80000m, 80000m), (80000m, 80000m, 70000m, 74000m), (74000m, 90000m, 74000m, 90000m));

        Assert.That(Hold(candles, LastPrice).Metrics.Liquidated, Is.False, "75 000 stays above 72 361.8");
        var result = Hold(candles, MarkPrice, marks);

        Assert.That(result.Metrics.Liquidated, Is.True);
        Assert.That(result.LiquidatedAt, Is.EqualTo(BacktestData.T0.AddMinutes(1).AddSeconds(40)), "on the second segment (O→H→L→C) of the second candle");
        Assert.That(result.Metrics.NetProfit, Is.EqualTo(-96.528m), "the 96 position margin at the bankruptcy price 72 000 + the entry fee");
    }

    [Test]
    public void MarkEqualToLast_GivesTheLastPriceResult()
    {
        // A DCA run with many fills and a liquidation (10x isolated through a 40 % fall), and the hold benchmark.
        var candles = BacktestData.Synthetic(days: 2, trendPct: -40, amplitudePct: 2, periodHours: 3);
        var config = TestData.Tv1() with { MarginMode = MarginMode.Isolated };

        var last = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), LastPrice);
        var mark = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), MarkPrice, markPrices: candles);

        Assert.That(last.Fills, Is.Not.Empty);
        Assert.That(BacktestData.Json(mark with { Info = last.Info }), Is.EqualTo(BacktestData.Json(last)));

        var holdLast = Hold(candles, LastPrice);
        var holdMark = Hold(candles, MarkPrice, candles);
        Assert.That(holdLast.Metrics.Liquidated, Is.True);
        Assert.That(JsonSerializer.Serialize(holdMark), Is.EqualTo(JsonSerializer.Serialize(holdLast)));
    }

    [Test]
    public void MissingMarkCandles_FallBackToTheLastPrice_WithANotice()
    {
        var candles = BacktestData.Candles((80000m, 80000m, 80000m, 80000m), (80000m, 80000m, 70000m, 79000m), (79000m, 79500m, 78500m, 79000m));
        var marks = CandleSeries.Create([candles[0], candles[2] with { Low = 78900m }], TimeSpan.FromMinutes(1));

        Assert.That(Hold(candles, MarkPrice, marks).Metrics.Liquidated, Is.True, "the wick candle has no mark price - checked on the last price there");
        var result = BacktestRunner.Run(TestData.Tv1(), candles, null, TestData.BtcRules(), MarkPrice, markPrices: marks);
        Assert.That(result.Notices, Has.Some.EqualTo("Mark-Preis fehlte für 1 Kerzen – dort wurde die Liquidation am Last-Preis geprüft."));

        var withoutMarks = BacktestRunner.Run(TestData.Tv1(), candles, null, TestData.BtcRules(), MarkPrice);
        Assert.That(withoutMarks.Notices, Has.Some.EqualTo("Mark-Preis-Kerzen nicht verfügbar – die Liquidation wurde am Last-Preis geprüft."));
    }

    [Test]
    public void Funding_IsSettledAtTheMarkPrice()
    {
        var candles = BacktestData.Candles((80000m, 80000m, 80000m, 80000m), (80000m, 80000m, 80000m, 80000m));
        var marks = BacktestData.Candles((80800m, 80800m, 80800m, 80800m), (80800m, 80800m, 80800m, 80800m));
        var constant = new BacktestSettings { FundingMode = FundingMode.Constant, ConstantFundingRate = 0.0001m, SlippageBps = 0m };

        Assert.That(Hold(candles, constant).Metrics.Funding, Is.EqualTo(-0.096m), "−0.012 · 80 000 · 0.01 % at 00:00 UTC");
        Assert.That(Hold(candles, constant with { LiquidationTrigger = LiquidationTrigger.MarkPrice }, marks).Metrics.Funding, Is.EqualTo(-0.09696m),
            "at the mark price 80 800");
    }

    [Test]
    public void RunKeysOfRunsFromBeforeD3_StayTheSame()
    {
        var candles = BacktestData.Synthetic(days: 1);
        var json = JsonSerializer.Serialize(LastPrice, DcaConfigSchema.SerializerOptions);

        Assert.That(json, Does.Not.Contain("liquidationTrigger"), "null is left out - the serialized settings are part of the run key");
        Assert.That(JsonSerializer.Serialize(MarkPrice, DcaConfigSchema.SerializerOptions), Does.Contain("\"liquidationTrigger\":\"MarkPrice\""));
        Assert.That(BacktestRunKey.Compute("1", "h", "f", MarkPrice, TestData.BtcRules()),
            Is.Not.EqualTo(BacktestRunKey.Compute("1", "h", "f", LastPrice, TestData.BtcRules())));

        // Mark prices only change the fingerprint when they are used.
        Assert.That(BacktestRunner.Fingerprint(candles, null, LastPrice, candles), Is.EqualTo(BacktestRunner.Fingerprint(candles, null, LastPrice)));
        Assert.That(BacktestRunner.Fingerprint(candles, null, MarkPrice, candles), Is.Not.EqualTo(BacktestRunner.Fingerprint(candles, null, MarkPrice)));
        Assert.That(BacktestRunner.Run(TestData.Tv1(), candles, null, TestData.BtcRules(), MarkPrice, markPrices: candles).Info.DataFingerprint,
            Is.EqualTo(BacktestRunner.Fingerprint(candles, null, MarkPrice, candles)));

        Assert.That(BacktestAssumptions.ForRun(new BacktestSettings(), TestData.Tv1()).LiquidationTrigger, Is.EqualTo(LiquidationTrigger.MarkPrice),
            "every new run liquidates on the mark price");
    }
}
