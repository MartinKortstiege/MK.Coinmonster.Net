using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Backtesting;

public enum BacktestEndReason
{
    /// <summary>The data ran out - a position may still be open (see the metrics).</summary>
    EndOfData,

    /// <summary>The bot stopped itself (profit target, max loss, stop loss with "stop bot", liquidation).</summary>
    BotStopped,

    /// <summary>The bot went to Error without an open position.</summary>
    Error,

    /// <summary>Ended early: the drawdown exceeded <see cref="BacktestRunOptions.MaxDrawdownPct"/> (optimizer).</summary>
    DrawdownLimit,

    /// <summary>Ended early at a liquidation (<see cref="BacktestRunOptions.StopAtLiquidation"/>) of an engine that
    /// would have gone on.</summary>
    Liquidated
}

public enum BacktestFillKind
{
    /// <summary>One of the bot's own orders (base, averaging, take-profit limit, market close).</summary>
    Order,

    /// <summary>The native stop loss triggered.</summary>
    StopLoss,

    /// <summary>The native market take profit triggered.</summary>
    TakeProfitStop,

    /// <summary>Closed by liquidation at the bankruptcy price.</summary>
    Liquidation
}

/// <summary>One execution - for the chart markers and the fill list.</summary>
/// <param name="OrderRef">The bot's order reference; null for stop/liquidation executions.</param>
public sealed record BacktestFill(DateTime Time, OrderRef? OrderRef, BacktestFillKind Kind, OrderSide Side, decimal Quantity, decimal Price,
    decimal Fee, bool IsMaker);

/// <summary>One bucket of the condensed equity curve (realized + unrealized).</summary>
public sealed record EquityPoint(DateTime Time, decimal Close, decimal Min, decimal Max);

/// <summary>
/// The key figures of a run (story DCA-4 AK3, formulas ARCHITEKTUR §5.6). Percentages are in PERCENT, drawdown also.
/// </summary>
public sealed record BacktestMetrics
{
    public required DateTime From { get; init; }
    public required DateTime To { get; init; }
    public int Candles { get; init; }

    /// <summary>Candles missing inside the data (exchange gaps).</summary>
    public int MissingCandles { get; init; }

    /// <summary>The bot's initial margin - the base of all percentages.</summary>
    public decimal InitialCapital { get; init; }

    public decimal FinalEquity { get; init; }

    /// <summary>FinalEquity − InitialCapital, including an open position at its last price.</summary>
    public decimal NetProfit { get; init; }

    public decimal NetProfitPct { get; init; }

    /// <summary>(1 + ROI)^(365/days) − 1 in percent; null for runs shorter than 7 days.</summary>
    public decimal? AnnualizedPct { get; init; }

    /// <summary>Sum of all exits' PnL before fees and funding.</summary>
    public decimal RealizedGross { get; init; }

    public decimal Fees { get; init; }

    /// <summary>Signed: negative = paid.</summary>
    public decimal Funding { get; init; }

    public int Cycles { get; init; }

    public int CyclesWon { get; init; }

    public decimal WinRatePct { get; init; }

    public TimeSpan AverageCycleDuration { get; init; }

    public TimeSpan MaxCycleDuration { get; init; }

    /// <summary>Σ winning cycles / |Σ losing cycles|; null without losing cycles.</summary>
    public decimal? ProfitFactor { get; init; }

    /// <summary>Largest peak-to-trough decline of the equity in percent of the peak.</summary>
    public decimal MaxDrawdownPct { get; init; }

    public decimal MaxDrawdownUsdt { get; init; }

    /// <summary>Most averaging orders filled in one cycle.</summary>
    public int MaxAveragingDepth { get; init; }

    /// <summary>Index = averaging orders filled, value = number of cycles.</summary>
    public IReadOnlyList<int> AveragingDepthHistogram { get; init; } = [];

    public decimal TimeInMarketPct { get; init; }

    /// <summary>Highest initial margin bound by the open position.</summary>
    public decimal MaxBoundMargin { get; init; }

    /// <summary>Closest the price came to the estimated liquidation price, in percent of the price; null without position.</summary>
    public decimal? MinLiquidationDistancePct { get; init; }

    public bool Liquidated { get; init; }

    /// <summary>Candles with fills above AND below their open - the intrabar model decided their outcome.</summary>
    public int AmbiguousCandles { get; init; }

    public BacktestEndReason EndReason { get; init; }

    public BotStopReason? StopReason { get; init; }

    /// <summary>Signed open position at the end (0 = flat).</summary>
    public decimal OpenPositionQuantity { get; init; }

    public decimal OpenPositionAveragePrice { get; init; }

    public decimal OpenPositionUnrealized { get; init; }

    /// <summary>"Start gesperrt durch …" (I2): per gate how often and how long it kept the bot from starting a cycle,
    /// by gate name; null when no gate ever blocked (runs stored before keep their metrics JSON).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<GateBlockStatistic>? GateBlocks { get; init; }

    /// <summary>"Zurückgehaltene MOs" (I3): averaging levels the averaging condition held back at least once, over all
    /// cycles including one still open at the end; null for configurations without averaging condition.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? HeldBackAveragingOrders { get; init; }

    /// <summary>"Verpasste Levels" (I3): levels the price reached while the condition held them back and that were not
    /// filled later in their cycle; null for configurations without averaging condition.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? MissedAveragingLevels { get; init; }

    /// <summary>"Impuls-Ritte" (DCA-17): cycles whose take profit became an impulse ride, a ride still open at the end
    /// included; null for configurations without impulse trailing.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? ImpulseRides { get; init; }

    /// <summary>"Mehrgewinn" (DCA-17): over the finished rides, their net result minus what the regular TP would have
    /// made (taker exit and slippage included); null without impulse trailing.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? ImpulseExtraPnl { get; init; }

    /// <summary>The finished rides by what ended them; null without impulse trailing.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImpulseExitCounts? ImpulseExits { get; init; }

    /// <summary>"Wiedereinstiege" (DCA-18): starts after pullback and reversal; null for configurations without reentry
    /// (as all the reentry figures).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? Reentries { get; init; }

    /// <summary>Starts after the time limit (setting "normal starten").</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? ReentryTimeLimitStarts { get; init; }

    /// <summary>"Ø Wartezeit": from the profit close to the release, over the finished waits; null when none finished.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TimeSpan? AverageReentryWait { get; init; }

    /// <summary>"Verpasste Bewegungen": waits in which the price ran on by the pullback's size beyond the exit price
    /// before any pullback - a wait still open at the end included.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? ReentryMissedMoves { get; init; }

    /// <summary>At the end of the data the bot still waited for its reentry, since then; null otherwise.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? ReentryWaitingSince { get; init; }

    /// <summary>"TP am Level" (DCA-21): per level family the closed cycles whose take profit sat there at the end and how
    /// many of them closed at it ("Trefferquote"); null for configurations without the block (as all the level figures).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<LevelHitStatistic>? LevelTakeProfits { get; init; }

    /// <summary>Closed cycles that ran with the percentage take profit (no level when the position opened and after).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? PercentTakeProfitCycles { get; init; }

    /// <summary>"Ø RR beim Start" over the closed cycles that opened with a level; null when none did.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? AverageStartRr { get; init; }

    /// <summary>"SL am Level" (DCA-22): per level family the closed cycles whose stop sat behind it before the break-even and
    /// how many of them were stopped out (<see cref="LevelHitStatistic.Hits"/>); null without the block (as all its figures).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<LevelHitStatistic>? StopLossLevels { get; init; }

    /// <summary>"Einstand ausgelöst": closed cycles that reached the break-even.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? BreakEvens { get; init; }

    /// <summary>"Ausstiege auf Einstand": of those, closed by the stop (break-even or a level above it).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? BreakEvenExits { get; init; }

    /// <summary>"Gesicherter Gewinn": the net result of the exits on the raised stop (≥ 0 per exit without funding).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? BreakEvenExitPnl { get; init; }

    /// <summary>"Leiter bis zum Level" (DCA-23): closed cycles whose ladder ended at the stop's level; null with the fixed ladder.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? LadderToLevelCycles { get; init; }

    /// <summary>"Ø Abdeckung" of those ladders in percent; null when none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? AverageLadderCoveragePct { get; init; }

    /// <summary>"Einstieg nach Level-Retest" (DCA-24): per level family the closed cycles its retest started and how many of
    /// them were won (<see cref="LevelHitStatistic.Hits"/>); null without the block.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<LevelHitStatistic>? LevelRetests { get; init; }
}

/// <param name="Family">The level family of the take profit at the cycle's close.</param>
/// <param name="Cycles">Closed cycles with their TP at such a level.</param>
/// <param name="Hits">Of these, closed at the TP (limit fill or impulse ride).</param>
public sealed record LevelHitStatistic(Features.LevelFamily Family, int Cycles, int Hits);

/// <summary>Finished impulse rides per exit trigger (DCA-17).</summary>
public sealed record ImpulseExitCounts(int Pullback, int Fade, int Floor, int MaxDuration);

/// <param name="Gate">The gate's name (e.g. "PumpDump", "rsi(14)@1h &lt; 35").</param>
/// <param name="Episodes">Times it started blocking while the bot waited for a start.</param>
/// <param name="BlockedTime">Total time it blocked (with others possibly blocking at the same time).</param>
public sealed record GateBlockStatistic(string Gate, int Episodes, TimeSpan BlockedTime);

/// <summary>Everything needed to reproduce a run (ARCHITEKTUR §7.2): same info → bit-identical result.</summary>
public sealed record BacktestRunInfo(
    string EngineVersion,
    string DataFingerprint,
    DateTime From,
    DateTime To,
    int Candles,
    BacktestSettings Settings,
    SymbolTradingRules Rules)
{
    public string? ConfigHash { get; init; }

    public int? ConfigSchemaVersion { get; init; }

    /// <summary>Where the candles and funding were read from - the host's store key, e.g. "Binance-Archiv" for
    /// Binance's zip archive (decided 2026-10-26); null in runs from before, which read the configuration's exchange.</summary>
    public string? DataExchange { get; init; }

    /// <summary>The symbol under <see cref="DataExchange"/>; null = the configuration's symbol.</summary>
    public string? DataSymbol { get; init; }

    /// <summary>The market context provider's <see cref="Market.IMarketContextProvider.Identity"/> (I1: indicator
    /// version, features, history before the period) - part of the run key; null for runs without features.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? MarketContextIdentity { get; init; }
}

public sealed record BacktestResult(
    BacktestRunInfo Info,
    BacktestMetrics Metrics,
    IReadOnlyList<CycleSummary> Cycles,
    IReadOnlyList<BacktestFill> Fills,
    IReadOnlyList<EquityPoint> EquityCurve,
    IReadOnlyList<string> Notices)
{
    /// <summary>"Everything at the start and hold" over the same data - added by the host after the run (a separate
    /// simulation the stage-3 optimizer doesn't need for every candidate); null in runs stored before it existed.</summary>
    public HoldBenchmark? Benchmark { get; init; }
}
