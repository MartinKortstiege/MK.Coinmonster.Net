namespace CryptoManager.Net.Bots.Backtesting;

public enum FundingMode
{
    /// <summary>Real funding settlements from the exchange's history (falls back to <see cref="Off"/> with a notice
    /// when none are available).</summary>
    Historical,

    /// <summary><see cref="BacktestSettings.ConstantFundingRate"/> every 8 hours at 00:00/08:00/16:00 UTC.</summary>
    Constant,
    Off
}

public enum IntrabarModel
{
    /// <summary>TradingView's broker-emulator assumption: if the high is closer to the open than the low,
    /// O→H→L→C, otherwise O→L→H→C.</summary>
    TradingView,

    /// <summary>The extreme that hurts the current position comes first (Long: low first, Short: high first); without
    /// a position the TradingView heuristic applies.</summary>
    Pessimistic
}

/// <summary>Assumptions of a backtest run (ARCHITEKTUR §7.2) - NOT part of the config and its hash, but stored with
/// every run, since they change the result.</summary>
public sealed record BacktestSettings
{
    /// <summary>Overrides the symbol rules' maker fee (FRACTION); null = the rules' value.</summary>
    public decimal? MakerFeeRate { get; init; }

    /// <summary>Overrides the symbol rules' taker fee (FRACTION); null = the rules' value.</summary>
    public decimal? TakerFeeRate { get; init; }

    /// <summary>Adverse slippage of market and stop executions in basis points (2 = 0.02 %).</summary>
    public decimal SlippageBps { get; init; } = 2m;

    public FundingMode FundingMode { get; init; } = FundingMode.Historical;

    /// <summary>Rate per 8-hour settlement for <see cref="FundingMode.Constant"/> (FRACTION, positive = longs pay).</summary>
    public decimal ConstantFundingRate { get; init; } = 0.0001m;

    /// <summary>Account equity backing a CROSS position; null = the bot's initial margin (conservative: then cross
    /// behaves like isolated with all orders filled).</summary>
    public decimal? AccountEquity { get; init; }

    public IntrabarModel IntrabarModel { get; init; } = IntrabarModel.TradingView;

    /// <summary>Bucket size of the condensed equity curve (close/min/max per bucket).</summary>
    public TimeSpan EquitySampling { get; init; } = TimeSpan.FromHours(1);
}
