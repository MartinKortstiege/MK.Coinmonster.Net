using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>P8 (Nachtrag aus P7): editable backtest assumptions - bounds, checks, run form, and the account equity
/// reaching the panel's preview.</summary>
public class BacktestAssumptionsTests
{
    private static DcaBotConfig Cross(decimal margin = 100m) => DcaBotConfig.CreateDefault("Bybit", "BTCUSDT") with
    {
        MarginMode = MarginMode.Cross,
        BaseOrder = new BaseOrderSettings { Margin = margin * 0.25m },
        Averaging = new AveragingSettings { Margin = margin * 0.75m }
    };

    [Test]
    public void Defaults_AreValid_AndUnchangedByNormalize()
    {
        var settings = new BacktestSettings();

        Assert.That(BacktestAssumptions.Validate(settings, Cross()), Is.Empty);
        Assert.That(BacktestAssumptions.Normalize(settings), Is.EqualTo(settings));
    }

    [Test]
    public void Normalize_ClampsEveryEditableValue()
    {
        var settings = new BacktestSettings
        {
            MakerFeeRate = -0.05m,
            TakerFeeRate = 0.5m,
            SlippageBps = -3m,
            ConstantFundingRate = 0.2m,
            AccountEquity = 0m
        };

        var normalized = BacktestAssumptions.Normalize(settings);

        Assert.Multiple(() =>
        {
            Assert.That(normalized.MakerFeeRate, Is.EqualTo(BacktestAssumptions.MinFeeRate), "maker rebates down to −0.1 %");
            Assert.That(normalized.TakerFeeRate, Is.EqualTo(BacktestAssumptions.MaxFeeRate));
            Assert.That(normalized.SlippageBps, Is.Zero);
            Assert.That(normalized.ConstantFundingRate, Is.EqualTo(BacktestAssumptions.MaxFundingRate));
            Assert.That(normalized.AccountEquity, Is.Null, "0 = not set");
            Assert.That(BacktestAssumptions.Validate(normalized, Cross()), Is.Empty);
        });
    }

    [Test]
    public void Validate_ReportsOutOfRangeInput()
    {
        var settings = new BacktestSettings { TakerFeeRate = 0.02m, SlippageBps = 500m, FundingMode = FundingMode.Constant, ConstantFundingRate = -0.05m };

        var fields = BacktestAssumptions.Validate(settings, Cross()).Select(i => i.Field);

        Assert.That(fields, Is.EquivalentTo(new[] { "MakerFeeRate", "SlippageBps", "ConstantFundingRate" }));
    }

    [Test]
    public void AccountEquity_BelowTheMargin_BlocksCrossOnly()
    {
        var settings = new BacktestSettings { AccountEquity = 50m };

        Assert.That(BacktestAssumptions.Validate(settings, Cross(margin: 100m)).Single().Field, Is.EqualTo("AccountEquity"));
        Assert.That(BacktestAssumptions.Validate(settings, Cross(margin: 100m) with { MarginMode = MarginMode.Isolated }), Is.Empty,
            "isolated positions are backed by their own margin");
    }

    [Test]
    public void ForRun_DropsAnAccountEquityThatChangesNothing()
    {
        var config = Cross(margin: 100m);

        Assert.That(BacktestAssumptions.ForRun(new BacktestSettings { AccountEquity = 100m }, config).AccountEquity, Is.Null, "= initial margin = default");
        Assert.That(BacktestAssumptions.ForRun(new BacktestSettings { AccountEquity = 500m }, config with { MarginMode = MarginMode.Isolated }).AccountEquity, Is.Null);
        Assert.That(BacktestAssumptions.ForRun(new BacktestSettings { AccountEquity = 500m }, config).AccountEquity, Is.EqualTo(500m));
    }

    [Test]
    public void ForRun_GivesEquivalentAssumptionsTheSameRunKey()
    {
        var config = Cross(margin: 100m);
        var a = BacktestAssumptions.ForRun(new BacktestSettings(), config);
        var b = BacktestAssumptions.ForRun(new BacktestSettings { AccountEquity = 100m }, config);

        Assert.That(BacktestRunKey.Compute("1", "h", "f", a, TestData.BtcRules()), Is.EqualTo(BacktestRunKey.Compute("1", "h", "f", b, TestData.BtcRules())));
    }

    [Test]
    public void AccountEquity_ChangesTheResultOfACrossBacktest()
    {
        // Same config, same data: more equity behind the cross position moves the liquidation away - the assumption
        // really reaches the simulation (and is part of the run key).
        var config = TestData.Tv1() with { MarginMode = MarginMode.Cross };
        var candles = BacktestData.Synthetic(days: 2, amplitudePct: 6);
        var thin = BacktestRunner.Run(config, candles, null, TestData.BtcRules(), BacktestAssumptions.ForRun(new BacktestSettings { FundingMode = FundingMode.Off }, config));
        var thick = BacktestRunner.Run(config, candles, null, TestData.BtcRules(),
            BacktestAssumptions.ForRun(new BacktestSettings { FundingMode = FundingMode.Off, AccountEquity = 10_000m }, config));

        Assert.That(thick.Metrics.MinLiquidationDistancePct, Is.GreaterThan(thin.Metrics.MinLiquidationDistancePct!.Value));
        Assert.That(BacktestRunKey.Of(thick), Is.Not.EqualTo(BacktestRunKey.Of(thin)));
    }

    [Test]
    public void CrossAccountEquity_ReachesThePreview()
    {
        var config = Cross(margin: 100m) with { Leverage = 25m };
        var editor = new DcaConfigEditor(config, new DcaEditorMarket(TestData.BtcPrice, TestData.BtcRules()));
        var liquidationWithMargin = editor.Plan!.LastOrder.LiquidationPrice!.Value;

        editor.SetAccountEquity(BacktestAssumptions.CrossAccountEquity(new BacktestSettings { AccountEquity = 5_000m }, config));

        Assert.That(editor.ValidationContext.CrossAccountEquity, Is.EqualTo(5_000m));
        Assert.That(editor.Plan!.LastOrder.LiquidationPrice, Is.LessThan(liquidationWithMargin), "a long's cross liquidation moves down with more equity");
        Assert.That(BacktestAssumptions.CrossAccountEquity(new BacktestSettings { AccountEquity = 5_000m }, config with { MarginMode = MarginMode.Isolated }), Is.Null);
    }
}
