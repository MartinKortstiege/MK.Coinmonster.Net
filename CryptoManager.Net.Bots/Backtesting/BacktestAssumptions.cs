using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Backtesting;

/// <summary>A problem with the backtest assumptions that blocks a run (German message).</summary>
/// <param name="Field">Property name of <see cref="BacktestSettings"/>.</param>
public sealed record AssumptionIssue(string Field, string Message);

/// <summary>
/// Bounds, checks and the run form of the user-editable backtest assumptions (Userstories §3, area "Backtest"):
/// fees, slippage, funding, account equity (cross only) and the intrabar model. Pure, so the panel, a future server
/// run and the stage-3 optimizer treat them alike.
/// </summary>
public static class BacktestAssumptions
{
    /// <summary>Negative maker fees (rebates) exist - down to −0.1 %.</summary>
    public const decimal MinFeeRate = -0.001m;

    public const decimal MaxFeeRate = 0.01m;

    public const decimal MaxSlippageBps = 100m;

    /// <summary>Per 8-hour settlement, both directions.</summary>
    public const decimal MaxFundingRate = 0.01m;

    /// <summary>Brings input into its bounds (fees, slippage, constant funding rate; a non-positive account equity
    /// means "not set"). Nothing that needs the bot's margin - <see cref="Validate"/> reports that.</summary>
    public static BacktestSettings Normalize(BacktestSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings with
        {
            MakerFeeRate = settings.MakerFeeRate is { } maker ? Math.Clamp(maker, MinFeeRate, MaxFeeRate) : null,
            TakerFeeRate = settings.TakerFeeRate is { } taker ? Math.Clamp(taker, 0m, MaxFeeRate) : null,
            SlippageBps = Math.Clamp(settings.SlippageBps, 0m, MaxSlippageBps),
            ConstantFundingRate = Math.Clamp(settings.ConstantFundingRate, -MaxFundingRate, MaxFundingRate),
            AccountEquity = settings.AccountEquity is > 0 ? settings.AccountEquity : null
        };
    }

    /// <summary>Errors that block a backtest of <paramref name="config"/> with these assumptions.</summary>
    public static IReadOnlyList<AssumptionIssue> Validate(BacktestSettings settings, DcaBotConfig config)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(config);

        var issues = new List<AssumptionIssue>();
        if (settings.MakerFeeRate is < MinFeeRate or > MaxFeeRate || settings.TakerFeeRate is < 0m or > MaxFeeRate)
        {
            issues.Add(new AssumptionIssue(nameof(BacktestSettings.MakerFeeRate), "Gebühren müssen zwischen −0.1 % (Maker) bzw. 0 % (Taker) und 1 % liegen."));
        }

        if (settings.SlippageBps is < 0m or > MaxSlippageBps)
        {
            issues.Add(new AssumptionIssue(nameof(BacktestSettings.SlippageBps), "Die Slippage muss zwischen 0 und 100 bps liegen."));
        }

        if (settings.FundingMode == FundingMode.Constant && Math.Abs(settings.ConstantFundingRate) > MaxFundingRate)
        {
            issues.Add(new AssumptionIssue(nameof(BacktestSettings.ConstantFundingRate), "Die konstante Funding-Rate muss zwischen −1 % und 1 % je 8 Stunden liegen."));
        }

        if (config.MarginMode == MarginMode.Cross && settings.AccountEquity is { } equity && equity < config.InitialMargin)
        {
            issues.Add(new AssumptionIssue(nameof(BacktestSettings.AccountEquity),
                "Das Kontokapital muss mindestens der anfänglichen Marge entsprechen - die Marge liegt ja selbst auf dem Konto."));
        }

        return issues;
    }

    /// <summary>
    /// The assumptions as a run uses them: the account equity only matters for cross margin (isolated positions
    /// are backed by their own margin) and equal to the initial margin it is the default - in both cases it is
    /// dropped, so equivalent assumptions give the same <see cref="BacktestRunKey"/> and the stored run is found.
    /// Every new run liquidates on the mark price (decided 2026-10-26, D3) - not a choice in the panel.
    /// </summary>
    public static BacktestSettings ForRun(BacktestSettings settings, DcaBotConfig config)
    {
        var normalized = Normalize(settings) with { LiquidationTrigger = LiquidationTrigger.MarkPrice };
        return config.MarginMode == MarginMode.Isolated || normalized.AccountEquity == config.InitialMargin
            ? normalized with { AccountEquity = null }
            : normalized;
    }

    /// <summary>The equity cross liquidation is estimated with - what the panel's preview and V04 must use too, or
    /// panel and backtest disagree.</summary>
    public static decimal? CrossAccountEquity(BacktestSettings settings, DcaBotConfig config)
        => config.MarginMode == MarginMode.Cross ? Normalize(settings).AccountEquity : null;
}
