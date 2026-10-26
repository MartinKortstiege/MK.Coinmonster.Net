using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Tests;

public class DataSourceMappingTests
{
    private static readonly DateTime T0 = new(2026, 10, 26, 0, 0, 0, DateTimeKind.Utc);

    private static PerpSymbolInfo Perp(string exchange, string symbol, string baseAsset)
        => new(exchange, symbol, baseAsset, "USDT", TestData.BtcRules(), null, []);

    private static readonly IReadOnlyList<PerpSymbolInfo> Binance =
    [
        Perp("Binance", "BTCUSDT", "BTC"),
        Perp("Binance", "1000PEPEUSDT", "1000PEPE"),
        Perp("Binance", "1INCHUSDT", "1INCH"),
        Perp("Binance", "1MBABYDOGEUSDT", "1MBABYDOGE")
    ];

    private static Candle C(int hour, decimal close) => new(T0.AddHours(hour), close, close, close, close, 1m);

    [Test]
    public void FindCounterpart_MatchesBaseAndQuote_WhateverTheSymbolIsCalled()
    {
        Assert.That(BacktestDataSourceMapping.FindCounterpart(Perp("Bybit", "BTCUSDT", "BTC"), Binance)?.Symbol, Is.EqualTo("BTCUSDT"));
        Assert.That(BacktestDataSourceMapping.FindCounterpart(Perp("OKX", "BTC-USDT-SWAP", "BTC"), Binance)?.Symbol, Is.EqualTo("BTCUSDT"));
        Assert.That(BacktestDataSourceMapping.FindCounterpart(Perp("Bybit", "1000PEPEUSDT", "1000PEPE"), Binance)?.Symbol, Is.EqualTo("1000PEPEUSDT"),
            "same multiplier on both - same unit");
    }

    [Test]
    public void PrefixContract_IsNotMapped_ButNamedInTheMessage()
    {
        var bitgetPepe = Perp("Bitget", "PEPEUSDT", "PEPE");

        Assert.That(BacktestDataSourceMapping.FindCounterpart(bitgetPepe, Binance), Is.Null);
        var variant = BacktestDataSourceMapping.FindPrefixedVariant(bitgetPepe, Binance);
        Assert.That(variant?.Symbol, Is.EqualTo("1000PEPEUSDT"));
        Assert.That(BacktestDataSourceMapping.NoCounterpartMessage(bitgetPepe, "Binance", variant), Does.Contain("nur als 1000PEPEUSDT"));

        Assert.That(BacktestDataSourceMapping.FindPrefixedVariant(Perp("Bitget", "BABYDOGEUSDT", "BABYDOGE"), Binance)?.Symbol, Is.EqualTo("1MBABYDOGEUSDT"));
    }

    [Test]
    public void OneInch_IsACoin_NotAMultiplier()
    {
        Assert.That(BacktestDataSourceMapping.FindPrefixedVariant(Perp("Bitget", "INCHUSDT", "INCH"), Binance), Is.Null);

        var missing = Perp("Bybit", "XYZUSDT", "XYZ");
        Assert.That(BacktestDataSourceMapping.NoCounterpartMessage(missing, "Binance", null),
            Is.EqualTo("XYZUSDT gibt es nicht als Binance-Perpetual – Backtest nicht möglich (Backtest-Kerzen kommen aus dem Binance-Archiv)."));
    }

    [Test]
    public void Compare_UsesTheNewestCommonHour()
    {
        // The reference lacks the newest hour of the candidate.
        var comparison = BacktestDataSourceMapping.Compare([C(0, 100m), C(1, 101m), C(2, 102m)], [C(0, 100.1m), C(1, 100.98m)]);

        Assert.That(comparison, Is.Not.Null);
        Assert.That(comparison!.Value.OpenTime, Is.EqualTo(T0.AddHours(1)));
        Assert.That(BacktestDataSourceMapping.IsSameUnit(comparison.Value), Is.True, "0.02 % apart");
        Assert.That(BacktestDataSourceMapping.Compare([C(0, 1m)], [C(5, 1m)]), Is.Null, "no common hour");
    }

    [Test]
    public void Compare_DetectsAnotherPriceUnit()
    {
        // Bitget PEPEUSDT vs. a 1000PEPE contract: factor 1000 - or the same ticker for a different coin.
        var comparison = BacktestDataSourceMapping.Compare([C(3, 0.00001234m)], [C(3, 0.01234m)])!.Value;

        Assert.That(BacktestDataSourceMapping.IsSameUnit(comparison), Is.False);
        Assert.That(BacktestDataSourceMapping.IsSameUnit(BacktestDataSourceMapping.Compare([C(3, 103m)], [C(3, 100m)])!.Value), Is.False, "3 % apart");
        Assert.That(BacktestDataSourceMapping.IsSameUnit(BacktestDataSourceMapping.Compare([C(3, 101.9m)], [C(3, 100m)])!.Value), Is.True, "1.9 % apart");
        Assert.That(BacktestDataSourceMapping.UnitMismatchMessage(Perp("Bitget", "PEPEUSDT", "PEPE"), Perp("Binance", "1000PEPEUSDT", "1000PEPE"), comparison),
            Does.Contain("Faktor 0.001").And.Contain("Backtest nicht möglich"));
    }

    [Test]
    public void RunKey_IgnoresWhereTheDataWasReadFrom_ButNotTheRulesOfTheChosenExchange()
    {
        // D2: Binance candles, Bybit's (here: other) rules. The data itself is in the fingerprint; the source label is
        // display only - a run from before D2 (no label) keeps its key.
        var candles = BacktestData.Synthetic(days: 1);
        var settings = new BacktestSettings { FundingMode = FundingMode.Off };
        var result = BacktestRunner.Run(TestData.Tv1(), candles, null, TestData.BtcRules(), settings);
        var labelled = result with { Info = result.Info with { DataExchange = "Binance-Archiv", DataSymbol = "BTCUSDT" } };

        Assert.That(BacktestRunKey.Of(labelled), Is.EqualTo(BacktestRunKey.Of(result)));

        var otherFees = BacktestRunner.Run(TestData.Tv1(), candles, null, TestData.BtcRules() with { TakerFeeRate = 0.0006m }, settings);
        Assert.That(BacktestRunKey.Of(otherFees), Is.Not.EqualTo(BacktestRunKey.Of(result)), "the chosen exchange's fees are part of the key");
        Assert.That(otherFees.Info.Rules.TakerFeeRate, Is.EqualTo(0.0006m));

        var restored = BacktestResultSerializer.FromGzip(BacktestResultSerializer.ToGzip(labelled));
        Assert.That((restored.Info.DataExchange, restored.Info.DataSymbol), Is.EqualTo(("Binance-Archiv", "BTCUSDT")));
    }
}
