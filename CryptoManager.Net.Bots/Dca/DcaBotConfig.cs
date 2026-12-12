using System.Text.Json;
using System.Text.Json.Serialization;
using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>
/// The complete, immutable configuration of one DCA futures bot - exactly the schema in ARCHITEKTUR §4.1. The same
/// JSON travels from CoinMonsterMaui.Net (backtest) to the server (live bot) and later to the optimizer, so it is
/// versioned (<see cref="SchemaVersion"/>) and hashed over its canonical form (<see cref="DcaConfigSchema"/>).
/// </summary>
/// <remarks>
/// Property declaration order IS the canonical JSON property order - don't reorder properties casually, it changes
/// every config hash. Defaults of every property are the documented defaults (decided 2026-10-23, ARCHITEKTUR
/// §12.1) and must stay in sync with <see cref="Parameters.DcaParameterCatalog"/> (a test enforces this).
/// </remarks>
public sealed record DcaBotConfig
{
    public int SchemaVersion { get; init; } = DcaConfigSchema.CurrentVersion;

    public required string Exchange { get; init; }

    /// <summary>The exchange's PERPETUAL symbol (e.g. "BTCUSDT"), not the watchlist's spot id "Bybit-BTC-USDT".</summary>
    public required string Symbol { get; init; }

    public required TradeDirection Direction { get; init; }

    public required decimal Leverage { get; init; }

    public required MarginMode MarginMode { get; init; }

    public StartCondition StartCondition { get; init; } = new();

    public required BaseOrderSettings BaseOrder { get; init; }

    public required AveragingSettings Averaging { get; init; }

    public required TakeProfitSettings TakeProfit { get; init; }

    public required StopLossSettings StopLoss { get; init; }

    public required RiskSettings Risk { get; init; }

    public int CycleCooldownSeconds { get; init; }

    /// <summary>Stage 3 extension point (market phase / volume strategy / AI gates). Always empty in stage 1 - any
    /// entry is rejected by validation rule V01 instead of being silently ignored.</summary>
    public IReadOnlyList<EntryGateDefinition> EntryGates { get; init; } = [];

    /// <summary>"Dynamik" (DCA-16): the switchable building blocks that change the bot's behaviour. Null = the static bot
    /// as always - omitted from the canonical JSON then. What acts is <see cref="DcaDynamics.Effective"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DynamicsSettings? Dynamics { get; init; }

    /// <summary>"Anfängliche Marge" - derived, never stored: base order margin + total averaging margin.</summary>
    [JsonIgnore]
    public decimal InitialMargin => BaseOrder.Margin + Averaging.Margin;

    /// <summary>The documented default configuration (Bitsgap-style "DCA-Futures Bot erstellen" initial state).</summary>
    public static DcaBotConfig CreateDefault(string exchange, string symbol, TradeDirection direction = TradeDirection.Long) => new()
    {
        Exchange = exchange,
        Symbol = symbol,
        Direction = direction,
        Leverage = 10m,
        MarginMode = MarginMode.Cross,
        BaseOrder = new BaseOrderSettings(),
        Averaging = new AveragingSettings(),
        TakeProfit = new TakeProfitSettings(),
        StopLoss = new StopLossSettings(),
        Risk = new RiskSettings()
    };
}

public enum StartConditionKind
{
    /// <summary>"Sofort" - the only start condition in stages 1/2. Signal-based starts come with stage 3 via
    /// <see cref="DcaBotConfig.EntryGates"/>.</summary>
    Immediate
}

public enum DcaOrderType
{
    Limit,
    Market
}

public enum TakeProfitMode
{
    Regular,
    Trailing
}

public enum TakeProfitReference
{
    AveragePrice,
    BaseOrderPrice
}

public enum StopLossMode
{
    Regular,
    Trailing
}

public enum StopLossReference
{
    /// <summary>Bitsgap's "maximal gewichteter Durchschnittspreis": the average price as if ALL averaging orders
    /// were filled - fixed from the cycle's anchor on, so the stop doesn't move while averaging.</summary>
    MaxWeightedAverage,

    /// <summary>The current average price - the stop moves with every averaging fill.</summary>
    AveragePrice
}

public enum AfterStopLossAction
{
    StopBot,
    NewCycle
}

public enum ThresholdUnit
{
    PercentOfMargin,
    Usdt
}

public sealed record StartCondition
{
    public StartConditionKind Kind { get; init; } = StartConditionKind.Immediate;
}

public sealed record BaseOrderSettings
{
    /// <summary>"Betrag Basisorder, USDT" - margin, i.e. WITHOUT leverage.</summary>
    public decimal Margin { get; init; } = 25m;

    public DcaOrderType OrderType { get; init; } = DcaOrderType.Limit;

    /// <summary>A limit base order not (fully) filled after this many seconds is cancelled and re-priced.</summary>
    public int LimitTimeoutSec { get; init; } = 120;

    /// <summary>After this many re-prices the base order is placed as a market order.</summary>
    public int MaxReprices { get; init; } = 3;
}

public sealed record AveragingSettings
{
    /// <summary>"Betrag mittelwertb. Orders, USDT" - total margin of ALL averaging orders, WITHOUT leverage.</summary>
    public decimal Margin { get; init; } = 75m;

    public int Count { get; init; } = 5;

    /// <summary>Distance of the 1st averaging order from the anchor, in percent.</summary>
    public decimal StepPct { get; init; } = 1.5m;

    public decimal StepMultiplier { get; init; } = 1m;

    public decimal AmountMultiplier { get; init; } = 1m;

    /// <summary>"Limit aktiver Orders" - only the next N unfilled averaging orders rest on the exchange.</summary>
    public int MaxActive { get; init; } = 5;

    /// <summary>"Nachkauf-Bedingung" (I3, ARCHITEKTUR §9.6): averaging orders only while an indicator condition holds.
    /// Null = plain limit ladder as always - omitted from the canonical JSON then, so existing config hashes stay.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AveragingCondition? Condition { get; init; }
}

public enum AveragingConditionMode
{
    /// <summary>The next averaging orders rest as limits only while the condition holds at the candle close;
    /// otherwise unfilled ones are cancelled and placed again later. Never placed as a marketable limit - a level the
    /// price passed while held back is missed unless the price comes back.</summary>
    PlaceWhileTrue,

    /// <summary>No averaging orders on the book: at a candle close at or beyond a level with the condition holding,
    /// the bot buys (Short: sells) that level's quantity at market - taker fee and slippage.</summary>
    MarketAfterLevel
}

/// <summary>An averaging condition (I3): one of the I2 indicator conditions plus how the ladder obeys it.</summary>
public sealed record AveragingCondition
{
    public AveragingConditionMode Mode { get; init; } = AveragingConditionMode.PlaceWhileTrue;

    /// <summary>An I2 indicator condition (<c>IndicatorThreshold</c>, <c>PriceVsIndicator</c>, <c>IndicatorCross</c>).</summary>
    public required EntryGateDefinition Gate { get; init; }
}

public sealed record TakeProfitSettings
{
    public TakeProfitMode Mode { get; init; } = TakeProfitMode.Regular;

    public decimal Pct { get; init; } = 1.0m;

    public TakeProfitReference Reference { get; init; } = TakeProfitReference.AveragePrice;

    public DcaOrderType OrderType { get; init; } = DcaOrderType.Limit;

    /// <summary>Only used (and then required) in <see cref="TakeProfitMode.Trailing"/>.</summary>
    public decimal? TrailingActivationPct { get; init; }

    /// <summary>Only used (and then required) in <see cref="TakeProfitMode.Trailing"/>; must be below the
    /// activation.</summary>
    public decimal? TrailingDeviationPct { get; init; }
}

public sealed record StopLossSettings
{
    public bool Enabled { get; init; }

    public StopLossMode Mode { get; init; } = StopLossMode.Regular;

    public decimal Pct { get; init; } = 5m;

    public StopLossReference Reference { get; init; } = StopLossReference.MaxWeightedAverage;

    public AfterStopLossAction AfterHit { get; init; } = AfterStopLossAction.StopBot;
}

public sealed record RiskSettings
{
    public PumpDumpSettings PumpDump { get; init; } = new();

    public ThresholdSetting? TotalProfitTarget { get; init; }

    public ThresholdSetting? MaxTotalLoss { get; init; }

    public decimal? MaxPrice { get; init; }

    public decimal? MinPrice { get; init; }

    public bool ReinvestProfit { get; init; }
}

/// <summary>"Schutz vor Pump/Dump" - blocks the START of a new cycle after an abnormal move. The thresholds are
/// this project's own definition (Bitsgap does not document any), decided 2026-10-23.</summary>
public sealed record PumpDumpSettings
{
    public bool Enabled { get; init; } = true;

    public int WindowMinutes { get; init; } = 15;

    public decimal ThresholdPct { get; init; } = 3m;

    public int CooldownMinutes { get; init; } = 30;
}

public sealed record ThresholdSetting
{
    public decimal Value { get; init; }

    public ThresholdUnit Unit { get; init; } = ThresholdUnit.PercentOfMargin;
}

/// <summary>
/// Stage 3 placeholder: a named gate plus free-form settings (kept as raw JSON so a newer gate's parameters
/// round-trip unchanged). Stage 1 knows no gate kinds at all - see <see cref="DcaBotConfig.EntryGates"/>.
/// </summary>
public sealed record EntryGateDefinition
{
    public required string Kind { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Settings { get; init; }
}

/// <summary>
/// "Dynamik" (DCA-16, ARCHITEKTUR §9.7/§9.8): one optional sub-block per building block, each with its own on/off
/// switch, plus the main switch "Statisch/Dynamisch". Switched-off blocks keep their settings in the stored
/// configuration but don't act and don't count for a run (<see cref="DcaDynamics.Effective"/>).
/// </summary>
public sealed record DynamicsSettings
{
    /// <summary>Main switch: false = the static bot, whatever the blocks say.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>"Impuls-Trailing am TP" (DCA-17); null = not configured.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImpulseTrailingSettings? ImpulseTrailing { get; init; }

    /// <summary>"Wiedereinstieg nach Rücksetzer" (DCA-18); null = not configured.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReentrySettings? Reentry { get; init; }

    /// <summary>"TP am Level" (DCA-21); null = not configured.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LevelTakeProfitSettings? LevelTakeProfit { get; init; }

    /// <summary>"SL am Level und Einstand" (DCA-22); null = not configured.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LevelStopLossSettings? LevelStopLoss { get; init; }

    /// <summary>"Einstieg nach Level-Retest" (DCA-24); null = not configured.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LevelRetestSettings? LevelRetest { get; init; }
}

/// <summary>
/// "Impuls-Trailing am TP" (DCA-17, ARCHITEKTUR §9.7 A/B): runs the price up impulsively towards the take profit, the
/// limit TP is taken off the book; from the TP on the bot follows the price and takes the profit only when it falls back
/// by <see cref="DeviationPct"/>, the impulse fades, the floor stop is hit or <see cref="MaxRideMinutes"/> pass. Without
/// an impulse the TP works as always. Needs the regular take profit (V01).
/// </summary>
public sealed record ImpulseTrailingSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>Momentum rule (decided 2026-10-28 as the default): the move in the trade's direction over this window.</summary>
    public int WindowMinutes { get; init; } = 15;

    /// <summary>An impulse starts at a move of at least this much in <see cref="WindowMinutes"/> (Long: up).</summary>
    public decimal RisePct { get; init; } = 1.5m;

    /// <summary>It is over once the move falls below this (hysteresis, smaller than <see cref="RisePct"/>).</summary>
    public decimal FadePct { get; init; } = 0.5m;

    /// <summary>Instead of the momentum rule: an indicator condition (§9.5) - an impulse while it holds. Null = momentum.</summary>
    public EntryGateDefinition? Condition { get; init; }

    /// <summary>"Annäherungszone": the share of the way from the TP's reference price to the TP from which an impulse takes
    /// the limit TP off the book (50 = halfway).</summary>
    public decimal ApproachPct { get; init; } = 50m;

    /// <summary>Pullback from the best price since the TP that ends the ride.</summary>
    public decimal DeviationPct { get; init; } = 0.5m;

    /// <summary>The floor stop during the ride lies this far below the TP (Long); 0 = exactly at the TP (decided 2026-10-28:
    /// default 0.3 %).</summary>
    public decimal FloorBufferPct { get; init; } = 0.3m;

    /// <summary>The ride ends after this long at the latest; null = no limit.</summary>
    public int? MaxRideMinutes { get; init; }
}

/// <summary>What the bot does when <see cref="ReentrySettings.MaxWaitMinutes"/> passed without pullback and reversal.</summary>
public enum ReentryTimeout
{
    /// <summary>Keep waiting for pullback and reversal (decided 2026-10-28 as the default).</summary>
    Wait,

    /// <summary>Start the next cycle as without the block (gates still apply).</summary>
    Start
}

/// <summary>
/// "Wiedereinstieg nach Rücksetzer" (DCA-18, ARCHITEKTUR §9.7 C): after a cycle closed with a profit (TP, trailing TP,
/// impulse ride) the next one starts only once the price fell back by <see cref="PullbackPct"/> under the exit price
/// (Short: rose above it) and then turned by <see cref="ReversalPct"/> from the extreme since - or the
/// <see cref="ReversalCondition"/> holds. After a stop loss, a liquidation or a stop nothing changes.
/// </summary>
public sealed record ReentrySettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>"Rücksetzer": how far the price has to come back from the exit price before the bot gets ready.</summary>
    public decimal PullbackPct { get; init; } = 2m;

    /// <summary>"Drehung": once ready, the move back from the extreme since the pullback (Long: up from the low) that
    /// starts the next cycle. Smaller than <see cref="PullbackPct"/>.</summary>
    public decimal ReversalPct { get; init; } = 0.5m;

    /// <summary>Instead of <see cref="ReversalPct"/>: an indicator condition (§9.5) confirms the reversal at a candle close.
    /// Null = the percentage.</summary>
    public EntryGateDefinition? ReversalCondition { get; init; }

    /// <summary>After this long without a start, <see cref="OnTimeout"/> decides; null = no limit.</summary>
    public int? MaxWaitMinutes { get; init; }

    public ReentryTimeout OnTimeout { get; init; } = ReentryTimeout.Wait;
}

/// <summary>What the bot does when no level gives the take profit (DCA-21).</summary>
public enum LevelFallback
{
    /// <summary>No cycle starts (gate "RR zu klein") - decided 2026-10-28 as the default.</summary>
    NoStart,

    /// <summary>The percentage take profit as without the block.</summary>
    Percent
}

/// <summary>
/// "TP am Level" (DCA-21, ARCHITEKTUR §9.8 B/C): the take profit sits just before the nearest level (VWAP, POC, anchored
/// VWAP) beyond the average price whose reward/risk to the stop loss reaches <see cref="RrMin"/>; re-chosen at every
/// candle close and after every averaging fill, moved throttled. A cycle starts only when such a level exists for the base
/// order alone - or, with <see cref="LevelFallback.Percent"/>, with the percentage TP. Needs the stop loss (the risk).
/// </summary>
public sealed record LevelTakeProfitSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>The level families that count (ticks in the panel).</summary>
    public IReadOnlyList<Features.LevelFamily> Families { get; init; } =
        [Features.LevelFamily.VwapWeek, Features.LevelFamily.VwapMonth, Features.LevelFamily.PocDay, Features.LevelFamily.PocWeek];

    /// <summary>Swing size of the swing-anchored VWAPs.</summary>
    public int SwingPct { get; init; } = Features.LevelModel.DefaultSwingPct;

    /// <summary>Levels closer than this are one zone; its edge facing the price counts.</summary>
    public decimal ClusterPct { get; init; } = 0.2m;

    /// <summary>The TP lies at least this far beyond the average price - fees and a minimum profit.</summary>
    public decimal MinPct { get; init; } = 0.5m;

    /// <summary>Levels further away than this don't count.</summary>
    public decimal MaxPct { get; init; } = 10m;

    /// <summary>The limit TP lies this far before the level, so it fills before the price bounces off.</summary>
    public decimal BufferPct { get; init; } = 0.1m;

    /// <summary>Minimum reward/risk: (TP − A) / (A − SL).</summary>
    public decimal RrMin { get; init; } = 2m;

    public LevelFallback Fallback { get; init; } = LevelFallback.NoStart;

    /// <summary>The TP is moved only by at least this much (API limits live).</summary>
    public decimal MinMovePct { get; init; } = 0.05m;

    /// <summary>Away from the price the TP follows its level by at most this much per candle (no chasing a jumping level).</summary>
    public decimal MaxStepPct { get; init; } = 0.5m;

    /// <summary>Once the price is this close to the TP it stays where it is.</summary>
    public decimal FreezePct { get; init; } = 0.3m;
}

/// <summary>
/// "SL am Level und Einstand" (DCA-22, ARCHITEKTUR §9.8 C/D): the stop loss sits just behind the nearest level behind the
/// ladder (Long: under the last averaging order), at most <see cref="MaxPct"/> from the max. weighted average and before
/// the liquidation; it only ever moves in the profit direction. At <see cref="BreakEvenSettings.TriggerRr"/> it goes to
/// break-even or just behind the highest usable level between entry and price. Needs the regular stop loss switched on
/// (its percentage is the fallback).
/// </summary>
public sealed record LevelStopLossSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>The level families that count (ticks in the panel).</summary>
    public IReadOnlyList<Features.LevelFamily> Families { get; init; } =
        [Features.LevelFamily.VwapWeek, Features.LevelFamily.VwapMonth, Features.LevelFamily.PocDay, Features.LevelFamily.PocWeek];

    public int SwingPct { get; init; } = Features.LevelModel.DefaultSwingPct;

    public decimal ClusterPct { get; init; } = 0.2m;

    /// <summary>The stop lies this far behind the level ("unter VWAP oder POC").</summary>
    public decimal BufferPct { get; init; } = 0.2m;

    /// <summary>The stop lies at most this far from the max. weighted average ("nicht zu groß").</summary>
    public decimal MaxPct { get; init; } = 10m;

    /// <summary>No level behind the ladder: no start (default) or the percentage stop loss.</summary>
    public LevelFallback Fallback { get; init; } = LevelFallback.NoStart;

    /// <summary>DCA-23: the configured ladder (default) or, per cycle, a ladder that ends just before the stop's level.</summary>
    public LevelLadder Ladder { get; init; } = LevelLadder.Fixed;

    /// <summary>DCA-23: with <see cref="LevelLadder.ToLevel"/> a level closer than this coverage doesn't take the ladder - the
    /// next one further away does.</summary>
    public decimal LadderMinPct { get; init; } = 1m;

    public BreakEvenSettings BreakEven { get; init; } = new();
}

/// <summary>"DCA-Leiter und Level-SL" (DCA-23, ARCHITEKTUR §9.8 C).</summary>
public enum LevelLadder
{
    /// <summary>"Leiter fest": the ladder as configured, the stop behind the first level behind its last order.</summary>
    Fixed,

    /// <summary>"Leiter bis zum Level": coverage per cycle = distance to the stop's level minus the buffer, step after §5.2.</summary>
    ToLevel
}

/// <summary>"Einstand" (DCA-22, §9.8 D, decided 2026-10-28): at RR <see cref="TriggerRr"/> the stop goes behind the highest
/// usable level between break-even and price, else to break-even plus fees and buffer; then at every candle close the
/// same rule, never back.</summary>
public sealed record BreakEvenSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>The price reached A + triggerRr · (A − SL) (Long).</summary>
    public decimal TriggerRr { get; init; } = 1m;

    /// <summary>Break-even = average plus the fees plus this much - a stop exit there is no loss.</summary>
    public decimal BufferPct { get; init; } = 0.1m;

    /// <summary>A level closer to the price than this doesn't take the stop (it would trigger at once).</summary>
    public decimal MinGapPct { get; init; } = 0.3m;
}

/// <summary>
/// "Einstieg nach Level-Retest" (DCA-24, ARCHITEKTUR §9.8 E): a cycle starts only after the 1m close crossed a level from
/// below (Long; Short from above) - optionally impulsively - and then, within <see cref="ValidCandles"/>, a candle's low
/// touched the level within <see cref="TolerancePct"/> and the candle closed above it. Combined with the entry conditions
/// (AND) and the RR start check.
/// </summary>
public sealed record LevelRetestSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>The level families whose breakout and retest count.</summary>
    public IReadOnlyList<Features.LevelFamily> Families { get; init; } = [Features.LevelFamily.VwapWeek];

    public int SwingPct { get; init; } = Features.LevelModel.DefaultSwingPct;

    /// <summary>The retest has to come within this many 1m candles after the breakout.</summary>
    public int ValidCandles { get; init; } = 240;

    /// <summary>The low may stay this far above the level (Long) and still count as a touch.</summary>
    public decimal TolerancePct { get; init; } = 0.1m;

    /// <summary>Impulsive breakout: the close rose at least this much within <see cref="ImpulseWindowMinutes"/>; null = any.</summary>
    public decimal? ImpulsePct { get; init; }

    public int ImpulseWindowMinutes { get; init; } = 15;
}
