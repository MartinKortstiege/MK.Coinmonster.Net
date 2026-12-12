using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Tests;

internal static class TestData
{
    public const decimal BtcPrice = 80_000m;
    public const decimal EthPrice = 3_000m;

    /// <summary>BTCUSDT-like rules as used by test vector TV-1 (ARCHITEKTUR §5.8): tick 0.1, qty step 0.001,
    /// MMR 0.5 %, Bybit VIP0 fees.</summary>
    public static SymbolTradingRules BtcRules(decimal? maintenanceMarginRate = 0.005m, decimal? maxLeverage = 100m)
        => new(TickSize: 0.1m, QtyStep: 0.001m, MinQty: 0.001m, MinNotional: 5m, MaxLeverage: maxLeverage,
            MaintenanceMarginRate: maintenanceMarginRate, MakerFeeRate: 0.0002m, TakerFeeRate: 0.00055m);

    /// <summary>ETHUSDT-like rules without a reported MMR (the 1 % default applies).</summary>
    public static SymbolTradingRules EthRules()
        => new(TickSize: 0.01m, QtyStep: 0.01m, MinQty: 0.01m, MinNotional: 5m, MaxLeverage: 100m,
            MaintenanceMarginRate: null, MakerFeeRate: 0.0002m, TakerFeeRate: 0.00055m);

    /// <summary>Test vector TV-1 (ARCHITEKTUR §5.8): anchor 80 000, base 25, averaging 75 in 3 orders, step 1.5 %,
    /// step x1.2, amount x1.5, leverage 10, isolated, TP 1 % of the average, SL 5 % of the max. weighted average.</summary>
    public static DcaBotConfig Tv1(TradeDirection direction = TradeDirection.Long)
    {
        var defaults = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT", direction);
        return defaults with
        {
            Leverage = 10m,
            MarginMode = MarginMode.Isolated,
            BaseOrder = defaults.BaseOrder with { Margin = 25m },
            Averaging = defaults.Averaging with
            {
                Margin = 75m,
                Count = 3,
                StepPct = 1.5m,
                StepMultiplier = 1.2m,
                AmountMultiplier = 1.5m,
                MaxActive = 3
            },
            TakeProfit = defaults.TakeProfit with { Pct = 1m },
            StopLoss = defaults.StopLoss with { Enabled = true, Pct = 5m }
        };
    }
}
