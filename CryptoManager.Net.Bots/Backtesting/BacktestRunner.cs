using System.Globalization;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Backtesting;

/// <summary>
/// Runs a bot engine over historical candles against the <see cref="SimulatedVenue"/> (ARCHITEKTUR §7.2, story DCA-4).
/// The engine is the SAME one the live server runs (decision E1); this class only drives it: per candle the
/// intrabar path is walked segment by segment, every order/stop/liquidation reached on the way executes at its
/// price, the resulting events are fed back into the engine (whose new orders can fill later in the same segment),
/// and each segment end is reported as a price.
/// </summary>
/// <remarks>Pure and deterministic: same inputs → bit-identical result (no clock, no randomness). The candle series is
/// only read, so many runs may share one series in parallel (stage 3).</remarks>
public static class BacktestRunner
{
    /// <summary>Backtest of a DCA configuration - fee overrides of the settings applied to the symbol rules.</summary>
    /// <param name="markPrices">Mark price candles of the same interval (D3) - used when
    /// <see cref="BacktestSettings.LiquidationTrigger"/> is <see cref="LiquidationTrigger.MarkPrice"/>.</param>
    /// <param name="options">Metrics only / early abort (optimizer); null = a full run.</param>
    public static BacktestResult Run(DcaBotConfig config, CandleSeries candles, IReadOnlyList<FundingPoint>? funding, SymbolTradingRules rules,
        BacktestSettings settings, IMarketContextProvider? marketContext = null, IProgress<double>? progress = null, CancellationToken ct = default,
        CandleSeries? markPrices = null, BacktestRunOptions? options = null)
    {
        var effectiveRules = EffectiveRules(rules, settings);
        var simulation = new BacktestSimulation<DcaBotState>(new DcaEngine(), DcaBotState.Create("backtest", config, effectiveRules), config.InitialMargin,
            effectiveRules, settings, options ?? BacktestRunOptions.Full);
        var result = simulation.Run(candles, funding, markPrices, marketContext ?? NullMarketContextProvider.Instance, progress, ct);
        var metrics = config.Averaging.Condition == null ? result.Metrics : WithAveragingCondition(result.Metrics, simulation);
        metrics = DcaDynamics.ImpulseTrailing(config) == null ? metrics : WithImpulseTrailing(metrics, simulation);
        metrics = DcaDynamics.LevelTakeProfit(config) == null ? metrics : WithLevelTakeProfit(metrics, simulation.Cycles);
        metrics = DcaDynamics.LevelStopLoss(config) == null ? metrics : WithLevelStopLoss(metrics, simulation.Cycles, config);
        metrics = DcaDynamics.LevelRetest(config) == null ? metrics : metrics with { LevelRetests = simulation.Cycles.RetestHits() };
        return result with
        {
            Info = result.Info with { ConfigHash = DcaConfigSchema.ComputeHash(config), ConfigSchemaVersion = config.SchemaVersion },
            Metrics = DcaDynamics.Reentry(config) == null ? metrics : WithReentry(metrics, simulation.FinalState)
        };
    }

    /// <summary>DCA-18: the engine's reentry totals, plus a wait still open at the end.</summary>
    private static BacktestMetrics WithReentry(BacktestMetrics metrics, DcaBotState final)
    {
        var totals = final.ReentryTotals ?? new ReentryTotals();
        var finished = totals.Reentries + totals.TimeLimitStarts;
        return metrics with
        {
            Reentries = totals.Reentries,
            ReentryTimeLimitStarts = totals.TimeLimitStarts,
            AverageReentryWait = finished > 0 ? totals.TotalWait / finished : null,
            ReentryMissedMoves = totals.MissedMoves,
            ReentryWaitingSince = final.Reentry?.Since
        };
    }

    /// <summary>DCA-21: hit rate per level family, cycles with the percentage TP, average RR at the start.</summary>
    private static BacktestMetrics WithLevelTakeProfit(BacktestMetrics metrics, CycleStatistics cycles) => metrics with
    {
        LevelTakeProfits = cycles.LevelHits(),
        PercentTakeProfitCycles = cycles.PercentTakeProfitCycles,
        AverageStartRr = cycles.StartRrCount > 0 ? Math.Round(cycles.StartRrSum / cycles.StartRrCount, 2, MidpointRounding.AwayFromZero) : null
    };

    /// <summary>DCA-22: stops per level family, break-evens and the exits on the raised stop; DCA-23: the ladders to the level.</summary>
    private static BacktestMetrics WithLevelStopLoss(BacktestMetrics metrics, CycleStatistics cycles, DcaBotConfig config) => metrics with
    {
        StopLossLevels = cycles.StopLevelHits(),
        BreakEvens = cycles.BreakEvens,
        BreakEvenExits = cycles.BreakEvenExits,
        BreakEvenExitPnl = cycles.BreakEvenExitPnl,
        LadderToLevelCycles = DcaDynamics.LevelStopLoss(config)?.Ladder == LevelLadder.ToLevel ? cycles.LadderToLevelCycles : null,
        AverageLadderCoveragePct = cycles.LadderToLevelCycles > 0
            ? Math.Round(cycles.LadderCoverageSum / cycles.LadderToLevelCycles, 2, MidpointRounding.AwayFromZero)
            : null
    };

    /// <summary>DCA-17: rides (one still open at the end included), their extra profit and exits.</summary>
    private static BacktestMetrics WithImpulseTrailing(BacktestMetrics metrics, BacktestSimulation<DcaBotState> simulation)
    {
        var cycles = simulation.Cycles;
        var open = simulation.FinalState.Cycle is { Ride: not null } ? 1 : 0;
        return metrics with
        {
            ImpulseRides = cycles.ImpulseRides + open,
            ImpulseExtraPnl = cycles.ImpulseExtraPnl,
            ImpulseExits = new ImpulseExitCounts(cycles.ImpulseExitsOf(ImpulseExit.Pullback), cycles.ImpulseExitsOf(ImpulseExit.Fade),
                cycles.ImpulseExitsOf(ImpulseExit.Floor), cycles.ImpulseExitsOf(ImpulseExit.MaxDuration))
        };
    }

    /// <summary>I3: held-back and missed levels of the closed cycles plus the one still open at the end.</summary>
    private static BacktestMetrics WithAveragingCondition(BacktestMetrics metrics, BacktestSimulation<DcaBotState> simulation)
    {
        var open = simulation.FinalState.Cycle?.Ladder ?? [];
        return metrics with
        {
            HeldBackAveragingOrders = simulation.Cycles.AveragingHeldBack + open.Count(l => l.HeldBack),
            MissedAveragingLevels = simulation.Cycles.AveragingMissed + open.Count(l => l.ReachedWhileHeldBack && l.Status != LadderLevelStatus.Filled)
        };
    }

    /// <summary>The symbol rules with the settings' fee overrides applied - what a run simulates with and reports in
    /// <see cref="BacktestRunInfo.Rules"/> (and so part of its <see cref="BacktestRunKey"/>).</summary>
    public static SymbolTradingRules EffectiveRules(SymbolTradingRules rules, BacktestSettings settings) => rules with
    {
        MakerFeeRate = settings.MakerFeeRate ?? rules.MakerFeeRate,
        TakerFeeRate = settings.TakerFeeRate ?? rules.TakerFeeRate
    };

    /// <summary>The data fingerprint a run over these inputs reports in <see cref="BacktestRunInfo.DataFingerprint"/> -
    /// so a caller can look for a stored identical run BEFORE simulating. Funding and mark prices only count when they
    /// are actually used (historical mode with data; mark price liquidation with candles) - otherwise the run falls back
    /// and the fingerprint stays the one of a run without them.</summary>
    public static string Fingerprint(CandleSeries candles, IReadOnlyList<FundingPoint>? funding, BacktestSettings settings, CandleSeries? markPrices = null)
        => DataFingerprint.Compute(candles, settings.FundingMode == FundingMode.Historical && funding is { Count: > 0 } ? funding : null,
            UsesMarkPrices(settings, markPrices) ? markPrices : null);

    internal static bool UsesMarkPrices(BacktestSettings settings, CandleSeries? markPrices)
        => settings.LiquidationTrigger == LiquidationTrigger.MarkPrice && markPrices is { Count: > 0 };

    /// <summary>Generic over the engine - DCA is the only implementation so far.</summary>
    /// <param name="capital">The bot's own capital (initial margin) - base of equity, ROI and drawdown.</param>
    public static BacktestResult Run<TState>(IBotEngine<TState> engine, TState initialState, decimal capital, CandleSeries candles,
        IReadOnlyList<FundingPoint>? funding, SymbolTradingRules rules, BacktestSettings settings, IMarketContextProvider? marketContext = null,
        IProgress<double>? progress = null, CancellationToken ct = default, CandleSeries? markPrices = null, BacktestRunOptions? options = null)
        => new BacktestSimulation<TState>(engine, initialState, capital, rules, settings, options ?? BacktestRunOptions.Full)
            .Run(candles, funding, markPrices, marketContext ?? NullMarketContextProvider.Instance, progress, ct);
}

/// <summary>
/// Cycle figures of the metrics, summed up as the cycles close - in the same order and arithmetic as over a list, so a
/// metrics-only run (no cycle list) reports bit-identical values.
/// </summary>
internal sealed class CycleStatistics
{
    private readonly List<int> _depthHistogram = [];
    private long _durationTicks;

    public int Count { get; private set; }

    public int Won { get; private set; }

    public decimal Gains { get; private set; }

    public decimal Losses { get; private set; }

    public TimeSpan MaxDuration { get; private set; }

    public int MaxDepth { get; private set; }

    public int AveragingHeldBack { get; private set; }

    public int AveragingMissed { get; private set; }

    public int ImpulseRides { get; private set; }

    public decimal ImpulseExtraPnl { get; private set; }

    private readonly Dictionary<ImpulseExit, int> _impulseExits = [];

    public int ImpulseExitsOf(ImpulseExit exit) => _impulseExits.GetValueOrDefault(exit);

    private readonly SortedDictionary<Features.LevelFamily, (int Cycles, int Hits)> _levelHits = [];

    public int PercentTakeProfitCycles { get; private set; }

    public decimal StartRrSum { get; private set; }

    public int StartRrCount { get; private set; }

    /// <summary>Per level family in enum order; empty when no cycle closed with a level TP.</summary>
    public IReadOnlyList<LevelHitStatistic> LevelHits() => _levelHits.Select(p => new LevelHitStatistic(p.Key, p.Value.Cycles, p.Value.Hits)).ToList();

    private readonly SortedDictionary<Features.LevelFamily, (int Cycles, int Hits)> _stopLevelHits = [];

    public int BreakEvens { get; private set; }

    public int BreakEvenExits { get; private set; }

    public decimal BreakEvenExitPnl { get; private set; }

    public int LadderToLevelCycles { get; private set; }

    public decimal LadderCoverageSum { get; private set; }

    private readonly SortedDictionary<Features.LevelFamily, (int Cycles, int Won)> _retests = [];

    /// <summary>Per level family whose retest started a cycle, in enum order: cycles and won ones.</summary>
    public IReadOnlyList<LevelHitStatistic> RetestHits() => _retests.Select(p => new LevelHitStatistic(p.Key, p.Value.Cycles, p.Value.Won)).ToList();

    /// <summary>Per level family of the stop in enum order: cycles and stop-outs.</summary>
    public IReadOnlyList<LevelHitStatistic> StopLevelHits() => _stopLevelHits.Select(p => new LevelHitStatistic(p.Key, p.Value.Cycles, p.Value.Hits)).ToList();

    public void Add(CycleSummary cycle)
    {
        Count++;
        AveragingHeldBack += cycle.AveragingHeldBack;
        AveragingMissed += cycle.AveragingMissed;
        if (cycle.ImpulseExit is { } exit)
        {
            ImpulseRides++;
            ImpulseExtraPnl += cycle.ImpulseExtraPnl ?? 0;
            _impulseExits[exit] = _impulseExits.GetValueOrDefault(exit) + 1;
        }

        if (cycle.TakeProfitLevel is { } family)
        {
            var (cycles, hits) = _levelHits.GetValueOrDefault(family);
            _levelHits[family] = (cycles + 1, hits + (cycle.Reason is CloseReason.TakeProfit or CloseReason.ImpulseTrailing ? 1 : 0));
        }
        else
        {
            PercentTakeProfitCycles++;
        }

        if (cycle.StartRr is { } rr)
        {
            StartRrSum += rr;
            StartRrCount++;
        }

        var stopped = cycle.Reason is CloseReason.StopLoss or CloseReason.TrailingStopLoss;
        if (cycle.StopLossLevel is { } stopFamily)
        {
            var (stopCycles, stops) = _stopLevelHits.GetValueOrDefault(stopFamily);
            _stopLevelHits[stopFamily] = (stopCycles + 1, stops + (stopped && !cycle.BreakEven ? 1 : 0));
        }

        if (cycle.BreakEven)
        {
            BreakEvens++;
            if (stopped)
            {
                BreakEvenExits++;
                BreakEvenExitPnl += cycle.NetPnl;
            }
        }

        if (cycle.LadderCoveragePct is { } coverage)
        {
            LadderToLevelCycles++;
            LadderCoverageSum += coverage;
        }

        if (cycle.RetestLevel is { } retest)
        {
            var (retestCycles, won) = _retests.GetValueOrDefault(retest);
            _retests[retest] = (retestCycles + 1, won + (cycle.NetPnl > 0 ? 1 : 0));
        }

        if (cycle.NetPnl > 0)
        {
            Won++;
            Gains += cycle.NetPnl;
        }
        else if (cycle.NetPnl < 0)
        {
            Losses += cycle.NetPnl;
        }

        var duration = cycle.ClosedAt - cycle.StartedAt;
        _durationTicks += duration.Ticks;
        if (Count == 1 || duration > MaxDuration)
        {
            MaxDuration = duration;
        }

        if (cycle.AveragingOrdersFilled > MaxDepth)
        {
            MaxDepth = cycle.AveragingOrdersFilled;
        }

        while (_depthHistogram.Count <= cycle.AveragingOrdersFilled)
        {
            _depthHistogram.Add(0);
        }

        _depthHistogram[cycle.AveragingOrdersFilled]++;
    }

    /// <summary>Like Enumerable.Average over the tick counts: long sum, then double division.</summary>
    public TimeSpan AverageDuration => Count > 0 ? TimeSpan.FromTicks((long)((double)_durationTicks / Count)) : TimeSpan.Zero;

    /// <summary>Cycles per number of filled averaging orders, 0..<see cref="MaxDepth"/> (one entry, 0, without cycles).</summary>
    public int[] DepthHistogram()
    {
        var histogram = new int[MaxDepth + 1];
        for (var depth = 0; depth < _depthHistogram.Count; depth++)
        {
            histogram[depth] = _depthHistogram[depth];
        }

        return histogram;
    }
}

/// <summary>
/// "Start gesperrt durch …" per gate (I2), from the engine's journal: a GateBlocked entry names the gates blocking now
/// (<see cref="DcaEngine.GateSeparator"/>), GateOpened ends them all. The engine journals only changes while it waits
/// for a start - so this is exactly the time a gate kept a cycle from starting.
/// </summary>
internal sealed class GateBlockTracker
{
    private readonly Dictionary<string, DateTime> _since = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Episodes, TimeSpan Time)> _totals = new(StringComparer.Ordinal);

    public void Track(Journal journal, DateTime time)
    {
        if (journal.EventType is not (BotJournalEventType.GateBlocked or BotJournalEventType.GateOpened))
        {
            return;
        }

        var blocking = journal.EventType == BotJournalEventType.GateBlocked && journal.Trace.Data.TryGetValue("gates", out var gates)
            ? gates.Split(DcaEngine.GateSeparator, StringSplitOptions.RemoveEmptyEntries)
            : [];
        foreach (var gate in _since.Keys.Where(g => !blocking.Contains(g)).ToList())
        {
            End(gate, time);
        }

        foreach (var gate in blocking)
        {
            if (_since.TryAdd(gate, time))
            {
                var (episodes, total) = _totals.GetValueOrDefault(gate);
                _totals[gate] = (episodes + 1, total);
            }
        }
    }

    /// <summary>Ends what still blocks at <paramref name="end"/>; null when no gate ever blocked.</summary>
    public IReadOnlyList<GateBlockStatistic>? Complete(DateTime end)
    {
        foreach (var gate in _since.Keys.ToList())
        {
            End(gate, end);
        }

        return _totals.Count == 0
            ? null
            : _totals.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => new GateBlockStatistic(t.Key, t.Value.Episodes, t.Value.Time)).ToList();
    }

    private void End(string gate, DateTime time)
    {
        var since = _since[gate];
        _since.Remove(gate);
        var (episodes, total) = _totals[gate];
        _totals[gate] = (episodes, total + (time > since ? time - since : TimeSpan.Zero));
    }
}

internal sealed class BacktestSimulation<TState>
{
    /// <summary>Events one price point may cause before something is clearly wrong (an engine re-placing an order that
    /// fills again and again).</summary>
    private const int MaxCascade = 10_000;

    private const int ProgressInterval = 10_000;
    private static readonly TimeSpan ConstantFundingInterval = TimeSpan.FromHours(8);
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-CH");

    private readonly IBotEngine<TState> _engine;
    private readonly decimal _capital;
    private readonly SymbolTradingRules _rules;
    private readonly BacktestSettings _settings;
    private readonly SimulatedVenue _venue;
    private readonly EquityTracker _equity;
    private readonly Queue<BotEvent> _queue = new();
    private readonly List<BotEvent> _venueEvents = [];
    private readonly List<BotEvent> _executionEvents = [];
    private readonly BacktestRunOptions _options;
    private readonly List<CycleSummary> _cycles = [];
    private readonly CycleStatistics _cycleStatistics = new();
    private readonly GateBlockTracker _gateBlocks = new();
    private readonly List<string> _notices = [];
    private BacktestEndReason? _abortReason;

    private TState _state;
    private BotStatus _status = BotStatus.Draft;
    private BotStopReason? _stopReason;
    private string? _statusMessage;
    private bool _positionDuringCandle;
    private decimal _maxBoundMargin;
    private decimal? _minLiquidationDistancePct;

    private FundingMode _fundingMode;
    private IReadOnlyList<FundingPoint> _funding = [];
    private int _fundingIndex;
    private DateTime _nextConstantFunding;
    private DateTime _start;

    /// <summary>Mark price candles when the liquidation is checked on them (D3), else null.</summary>
    private CandleSeries? _marks;
    private int _markIndex;
    private int _candlesWithoutMark;

    /// <summary>The price the position was last valued at (<see cref="Track"/>) - the open position at the end too.</summary>
    private decimal _valuationPrice;

    public BacktestSimulation(IBotEngine<TState> engine, TState initialState, decimal capital, SymbolTradingRules rules, BacktestSettings settings,
        BacktestRunOptions options)
    {
        _engine = engine;
        _state = initialState;
        _capital = capital;
        _rules = rules;
        _settings = settings;
        _options = options;
        _venue = new SimulatedVenue(rules, settings.SlippageBps, settings.AccountEquity ?? capital, recordFills: !options.MetricsOnly);
        _equity = new EquityTracker(capital, settings.EquitySampling, recordCurve: !options.MetricsOnly);
    }

    /// <summary>The engine state after <see cref="Run"/>.</summary>
    public TState FinalState => _state;

    /// <summary>Sums over the closed cycles (also kept by metrics-only runs).</summary>
    public CycleStatistics Cycles => _cycleStatistics;

    private bool Finished => _abortReason != null || _status == BotStatus.Stopped || (_status == BotStatus.Error && _venue.Position == 0);

    /// <summary>The early aborts of <see cref="BacktestRunOptions"/> - checked after every candle.</summary>
    private void CheckAbort()
    {
        if (_options.StopAtLiquidation && _venue.Liquidated && _status != BotStatus.Stopped)
        {
            _abortReason = BacktestEndReason.Liquidated;
        }
        else if (_options.MaxDrawdownPct is { } limit && _equity.MaxDrawdownPct > limit)
        {
            _abortReason = BacktestEndReason.DrawdownLimit;
            _notices.Add(string.Create(German, $"Drawdown-Grenze {limit} % erreicht ({_equity.MaxDrawdownPct:0.##} %) – Lauf abgebrochen."));
        }
    }

    public BacktestResult Run(CandleSeries candles, IReadOnlyList<FundingPoint>? funding, CandleSeries? markPrices, IMarketContextProvider marketContext,
        IProgress<double>? progress, CancellationToken ct)
    {
        PrepareFunding(candles, funding);
        PrepareMarkPrices(candles, markPrices);
        if (candles.Gaps.Count > 0)
        {
            _notices.Add(string.Create(German,
                $"Datenlücken: {candles.Gaps.Sum(g => g.MissingCandles)} Kerzen fehlen in {candles.Gaps.Count} Lücken – dort wurde nicht simuliert."));
        }

        var info = new BacktestRunInfo(_engine.Version,
            BacktestRunner.Fingerprint(candles, funding, _settings, markPrices),
            candles.FirstOpenTime ?? default, candles.Count > 0 ? candles.LastOpenTime!.Value + candles.Interval : default,
            candles.Count, _settings, _rules) { MarketContextIdentity = marketContext.Identity };

        if (candles.Count == 0)
        {
            _notices.Add("Keine Kursdaten im Zeitraum.");
            return BuildResult(info, candles, processed: 0, end: default, lastPrice: 0);
        }

        _start = candles.OpenTime(0);
        var interval = candles.Interval;
        var third = interval / 3;
        var open0 = candles.Open(0);
        Dispatch(new BotStarted(_start, open0), open0);
        Track(_start, MarkCandleAt(candles.OpenTimeUnix(0)) is >= 0 and var firstMark ? _marks!.Open(firstMark) : open0);

        var previousClose = open0;
        decimal? previousMarkClose = null;
        var processed = 0;
        var end = _start;
        for (var i = 0; i < candles.Count && !Finished; i++)
        {
            if (i % ProgressInterval == 0)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((double)i / candles.Count);
            }

            var openTime = candles.OpenTime(i);
            var open = candles.Open(i);
            var high = candles.High(i);
            var low = candles.Low(i);
            var close = candles.Close(i);
            var mark = MarkCandleAt(candles.OpenTimeUnix(i));
            if (_marks != null && mark < 0)
            {
                _candlesWithoutMark++;
            }

            _venue.BeginCandle(open);
            _positionDuringCandle = _venue.Position != 0;

            // A jump between two candles - of the last price, or (D3) of the mark price alone.
            var markGap = mark >= 0 && previousMarkClose is { } markClose ? (markClose, _marks!.Open(mark)) : ((decimal, decimal)?)null;
            if (i > 0 && (open != previousClose || markGap is { } g && g.Item1 != g.Item2))
            {
                RunSegment(previousClose, open, openTime, gap: true, markGap);
            }

            ApplyDueFunding(openTime, mark >= 0 ? _marks!.Open(mark) : open);

            // The mark price path follows the candle's own order of the extremes, so both move up and down together.
            var highFirst = IntrabarPath.HighFirst(open, high, low, _settings.IntrabarModel, _venue.PositionSign);
            var path = IntrabarPath.Ordered(open, high, low, close, highFirst);
            var markPath = mark >= 0
                ? IntrabarPath.Ordered(_marks!.Open(mark), _marks.High(mark), _marks.Low(mark), _marks.Close(mark), highFirst)
                : (IntrabarPath?)null;
            var closeTime = openTime + interval;
            RunSegment(open, path.First, openTime + third, gap: false, markPath is { } m1 ? (m1.Open, m1.First) : null);
            RunSegment(path.First, path.Second, openTime + third + third, gap: false, markPath is { } m2 ? (m2.First, m2.Second) : null);
            RunSegment(path.Second, close, closeTime, gap: false, markPath is { } m3 ? (m3.Second, m3.Close) : null);
            previousMarkClose = markPath?.Close;

            if (_venue.CandleWasAmbiguous)
            {
                AmbiguousCandles++;
            }

            if (_positionDuringCandle)
            {
                CandlesInMarket++;
            }

            Dispatch(new CandleClosed(closeTime, candles[i], marketContext.GetContext(closeTime)), close);
            previousClose = close;
            end = closeTime;
            processed++;
            CheckAbort();
        }

        progress?.Report(1);
        // The last valuation is the last close - or its mark price when the liquidation is checked on it (D3).
        return BuildResult(info, candles, processed, end, _valuationPrice);
    }

    private int AmbiguousCandles { get; set; }

    private int CandlesInMarket { get; set; }

    // ================================================================================== event loop

    /// <summary>Feeds an event into the engine and lets the venue execute the resulting commands - repeatedly, until
    /// no new events arise (an order placed at a marketable price fills right away, its fill is the next event).</summary>
    private void Dispatch(BotEvent evt, decimal price)
    {
        _queue.Enqueue(evt);
        var steps = 0;
        while (_queue.TryDequeue(out var current))
        {
            if (++steps > MaxCascade)
            {
                throw new InvalidOperationException($"Backtest aborted: more than {MaxCascade} events at {current.Time:o} - the engine does not settle.");
            }

            var (state, commands) = _engine.Handle(_state, current);
            _state = state;
            foreach (var command in commands)
            {
                switch (command)
                {
                    case StatusChanged status:
                        _status = status.Status;
                        _stopReason = status.Reason;
                        _statusMessage = status.Message;
                        break;
                    case CycleClosed cycle:
                        _cycleStatistics.Add(cycle.Summary);
                        if (!_options.MetricsOnly)
                        {
                            _cycles.Add(cycle.Summary);
                        }

                        break;
                    case Journal journal:
                        _gateBlocks.Track(journal, current.Time);
                        break;
                    case ScheduleTimer:
                        break;
                    default:
                        _venueEvents.Clear();
                        _venue.Apply(command, current.Time, price, _venueEvents);
                        foreach (var venueEvent in _venueEvents)
                        {
                            _queue.Enqueue(venueEvent);
                        }

                        break;
                }
            }
        }
    }

    /// <summary>Walks one straight price move: executes every trigger reached, in path order (new orders become
    /// reachable from the fill price on), then reports the segment end to the engine.</summary>
    /// <param name="mark">The mark price's straight move in the same time (D3), or null. The liquidation is then checked
    /// on it instead of on the last price: both moves run in parallel, the liquidation happens at the fraction of the
    /// segment where the mark price reaches it - before every last-price trigger at the same or a later fraction (ties:
    /// liquidation first, as on the last price). Mark = last gives exactly the last-price result.</param>
    private void RunSegment(decimal from, decimal to, DateTime time, bool gap, (decimal From, decimal To)? mark = null)
    {
        var current = from;
        var triggers = 0;
        while (true)
        {
            var found = _venue.TryFindTrigger(current, to, out var trigger, includeLiquidation: mark == null);
            if (mark is { } m && _venue.MarkLiquidationFraction(m.From, m.To, Fraction(from, to, current)) is { } at
                && (!found || at <= Fraction(from, to, trigger.Price)))
            {
                // The last price at that moment - exactly the liquidation price when both prices move alike.
                var price = m.From == from && m.To == to ? _venue.LiquidationPrice!.Value : from + (to - from) * at;
                trigger = new VenueTrigger(VenueTriggerKind.Liquidation, price, null);
                found = true;
            }

            if (!found)
            {
                break;
            }

            if (++triggers > MaxCascade)
            {
                throw new InvalidOperationException($"Backtest aborted: more than {MaxCascade} triggers in one price segment at {time:o}.");
            }

            current = trigger.Price;
            _executionEvents.Clear();
            _venue.Execute(trigger, time, gap, to, _executionEvents);
            foreach (var evt in _executionEvents.ToArray())
            {
                Dispatch(evt, current);
            }

            Track(time, mark is { } mm ? mm.From + (mm.To - mm.From) * Fraction(from, to, current) : current);
        }

        Dispatch(new PriceObserved(time, to), to);
        Track(time, mark?.To ?? to);
    }

    /// <summary>Position of <paramref name="price"/> on the move from <paramref name="from"/> to <paramref name="to"/>, 0..1.</summary>
    private static decimal Fraction(decimal from, decimal to, decimal price) => from == to ? 0m : (price - from) / (to - from);

    /// <param name="price">The price the open position is valued at - the mark price when the liquidation is checked
    /// on it (D3: like the exchanges' position view, so a last-price wick that doesn't liquidate doesn't push the
    /// equity below the bankruptcy level either), else the last price. The liquidation distance is measured from it.</param>
    private void Track(DateTime time, decimal price)
    {
        _valuationPrice = price;
        _equity.Add(time, _capital + _venue.RealizedGross - _venue.Fees + _venue.Funding + _venue.Unrealized(price));
        if (_venue.Position == 0)
        {
            return;
        }

        _positionDuringCandle = true;
        if (_venue.PositionMargin > _maxBoundMargin)
        {
            _maxBoundMargin = _venue.PositionMargin;
        }

        if (_venue.LiquidationPrice is { } liquidation && price > 0)
        {
            var distance = Math.Abs(price - liquidation) / price * 100;
            if (_minLiquidationDistancePct == null || distance < _minLiquidationDistancePct)
            {
                _minLiquidationDistancePct = distance;
            }
        }
    }

    // ================================================================================== mark prices (D3)

    private void PrepareMarkPrices(CandleSeries candles, CandleSeries? markPrices)
    {
        if (_settings.LiquidationTrigger != LiquidationTrigger.MarkPrice)
        {
            return;
        }

        if (markPrices is not { Count: > 0 })
        {
            _notices.Add("Mark-Preis-Kerzen nicht verfügbar – die Liquidation wurde am Last-Preis geprüft.");
            return;
        }

        if (markPrices.Interval != candles.Interval)
        {
            throw new ArgumentException($"Mark price candles of {markPrices.Interval} for {candles.Interval} candles.", nameof(markPrices));
        }

        _marks = markPrices;
    }

    /// <summary>Index of the mark candle opening at <paramref name="openTime"/> (Unix seconds), −1 when there is none -
    /// candles are visited in order, so the search only moves forward.</summary>
    private int MarkCandleAt(long openTime)
    {
        if (_marks == null)
        {
            return -1;
        }

        while (_markIndex < _marks.Count && _marks.OpenTimeUnix(_markIndex) < openTime)
        {
            _markIndex++;
        }

        return _markIndex < _marks.Count && _marks.OpenTimeUnix(_markIndex) == openTime ? _markIndex : -1;
    }

    // ================================================================================== funding

    private void PrepareFunding(CandleSeries candles, IReadOnlyList<FundingPoint>? funding)
    {
        _fundingMode = _settings.FundingMode;
        if (_fundingMode == FundingMode.Historical && funding is not { Count: > 0 })
        {
            _fundingMode = FundingMode.Off;
            _notices.Add("Funding nicht verfügbar – ohne Funding simuliert.");
        }

        _funding = funding ?? [];
        if (candles.Count > 0)
        {
            var start = candles.OpenTime(0);
            var next = CoverageCalculator.Floor(start, ConstantFundingInterval);
            _nextConstantFunding = next < start ? next + ConstantFundingInterval : next;
            while (_fundingIndex < _funding.Count && _funding[_fundingIndex].Time < start)
            {
                _fundingIndex++;
            }
        }
    }

    private void ApplyDueFunding(DateTime openTime, decimal markPrice)
    {
        switch (_fundingMode)
        {
            case FundingMode.Historical:
                while (_fundingIndex < _funding.Count && _funding[_fundingIndex].Time <= openTime)
                {
                    SettleFunding(openTime, _funding[_fundingIndex++].Rate, markPrice);
                }

                break;
            case FundingMode.Constant:
                while (_nextConstantFunding <= openTime)
                {
                    SettleFunding(openTime, _settings.ConstantFundingRate, markPrice);
                    _nextConstantFunding += ConstantFundingInterval;
                }

                break;
        }
    }

    private void SettleFunding(DateTime time, decimal rate, decimal markPrice)
    {
        _executionEvents.Clear();
        _venue.ApplyFunding(time, rate, markPrice, _executionEvents);
        foreach (var evt in _executionEvents.ToArray())
        {
            Dispatch(evt, markPrice);
        }
    }

    // ================================================================================== result

    private BacktestResult BuildResult(BacktestRunInfo info, CandleSeries candles, int processed, DateTime end, decimal lastPrice)
    {
        var unrealized = _venue.Unrealized(lastPrice);
        var finalEquity = _capital + _venue.RealizedGross - _venue.Fees + _venue.Funding + unrealized;
        var netProfit = finalEquity - _capital;
        var netProfitPct = _capital > 0 ? netProfit / _capital * 100 : 0;
        var days = processed > 0 ? (end - _start).TotalDays : 0;

        // From the running sums, not the list - metrics-only runs keep no cycle list (O1).
        var cycles = _cycleStatistics;

        if (_status == BotStatus.Error && _statusMessage != null)
        {
            _notices.Add($"Bot-Fehler: {_statusMessage}");
        }

        var metrics = new BacktestMetrics
        {
            From = _start,
            To = processed > 0 ? end : _start,
            Candles = processed,
            MissingCandles = candles.Gaps.Sum(g => g.MissingCandles),
            InitialCapital = _capital,
            FinalEquity = finalEquity,
            NetProfit = netProfit,
            NetProfitPct = netProfitPct,
            AnnualizedPct = Annualized(netProfitPct, days),
            RealizedGross = _venue.RealizedGross,
            Fees = _venue.Fees,
            Funding = _venue.Funding,
            Cycles = cycles.Count,
            CyclesWon = cycles.Won,
            WinRatePct = cycles.Count > 0 ? (decimal)cycles.Won / cycles.Count * 100 : 0,
            AverageCycleDuration = cycles.AverageDuration,
            MaxCycleDuration = cycles.Count > 0 ? cycles.MaxDuration : TimeSpan.Zero,
            ProfitFactor = cycles.Losses < 0 ? cycles.Gains / -cycles.Losses : null,
            MaxDrawdownPct = _equity.MaxDrawdownPct,
            MaxDrawdownUsdt = _equity.MaxDrawdownUsdt,
            MaxAveragingDepth = cycles.MaxDepth,
            AveragingDepthHistogram = cycles.DepthHistogram(),
            TimeInMarketPct = processed > 0 ? (decimal)CandlesInMarket / processed * 100 : 0,
            MaxBoundMargin = _maxBoundMargin,
            MinLiquidationDistancePct = _minLiquidationDistancePct,
            Liquidated = _venue.Liquidated,
            AmbiguousCandles = AmbiguousCandles,
            EndReason = _abortReason
                        ?? (_status == BotStatus.Stopped ? BacktestEndReason.BotStopped
                            : _status == BotStatus.Error ? BacktestEndReason.Error
                            : BacktestEndReason.EndOfData),
            StopReason = _status is BotStatus.Stopped or BotStatus.Error ? _stopReason : null,
            OpenPositionQuantity = _venue.Position,
            OpenPositionAveragePrice = _venue.EntryPrice,
            OpenPositionUnrealized = unrealized,
            GateBlocks = _gateBlocks.Complete(processed > 0 ? end : _start)
        };

        if (_candlesWithoutMark > 0)
        {
            _notices.Add(string.Create(German,
                $"Mark-Preis fehlte für {_candlesWithoutMark} Kerzen – dort wurde die Liquidation am Last-Preis geprüft."));
        }

        if (metrics.AmbiguousCandles > 0)
        {
            _notices.Add(string.Create(German,
                $"{metrics.AmbiguousCandles} Kerzen mit Füllungen ober- und unterhalb des Eröffnungskurses – ihr Ergebnis hängt vom Intrabar-Modell ab."));
        }

        return new BacktestResult(info, metrics, _cycles.ToList(), _venue.Fills.ToList(), _equity.Complete().ToList(), _notices.ToList());
    }

    /// <summary>Largest annualized return still reported, in % - beyond it the figure says nothing and doesn't fit a
    /// decimal (found by O4's tests: +400 % in 8 days is 10³⁰ % a year, and the cast threw).</summary>
    private const double MaxAnnualizedPct = 1e15;

    /// <summary>(1 + ROI)^(365/days) − 1 in percent; null for runs shorter than 7 days, a total loss or beyond
    /// <see cref="MaxAnnualizedPct"/>.</summary>
    private static decimal? Annualized(decimal netProfitPct, double days)
    {
        if (days < 7 || 1 + netProfitPct / 100 <= 0)
        {
            return null;
        }

        var annualized = Math.Pow((double)(1 + netProfitPct / 100), 365.0 / days) - 1;
        return double.IsFinite(annualized) && annualized * 100 <= MaxAnnualizedPct ? (decimal)annualized * 100 : null;
    }
}
