namespace CryptoManager.Net.Charts.OrderPanel;

/// <summary>Snapshot of what OrderPanel wants drawn on the chart right now - raised via OrderPanel's
/// LevelsChanged whenever anything affecting these values changes (SL/TP price, the SL/TP on-off switches,
/// or the risk amounts they imply). TradingChartPage ignores an update whose Symbol no longer matches the
/// currently selected chart symbol (a stale render one tick behind an in-flight symbol switch) rather than
/// briefly drawing the previous symbol's levels on the new chart.</summary>
public record OrderPanelLevels(
    string Symbol,
    bool SlEnabled, double SlPrice, double SlAmount,
    bool TpEnabled, double TpPrice, double TpAmount);

public enum OrderSide
{
    Buy,
    Sell
}

public enum OrderPanelOrderType
{
    Market,
    Limit,
    Stop
}

/// <summary>Which of Stop-Loss-price/Lots the user is directly editing - the other one is derived from risk
/// and shown disabled (see README.md's "Positionsgrösse" section: "Lots folgen aus Risiko und Stop Loss"
/// bzw. "Stop Loss folgt aus Risiko und Lots").</summary>
public enum SizeMode
{
    /// <summary>User edits Stop Loss; Lots is computed from risk/SL distance.</summary>
    Size,

    /// <summary>User edits Lots; Stop Loss is computed from risk/Lots.</summary>
    StopLoss
}

public enum TargetMode
{
    RiskReward,
    Percent
}

/// <summary>Live instrument data the panel needs - bid/ask come from the real ticker once wired up
/// (see PROMPTS.md Prompt 4); mocked for now per README.md.</summary>
public record Instrument(string Symbol, double Bid, double Ask, double Pip, double LotSize, int PriceDecimals);

public record Account(double Balance);

public record MinTarget(TargetMode Mode, double Rr, double Pct);

/// <summary>User-configured risk rules - persisted per user in the real product (see README.md's "State"
/// section), evaluated fresh against every OrderDraft change. Settable (not init-only) so RuleBoard.razor can
/// two-way-bind MudBlazor inputs directly to these properties.</summary>
public class RuleSet
{
    public bool RequireSl { get; set; } = true;
    public double RiskPct { get; set; } = 0.4;
    public double MaxLeverage { get; set; } = 5;
    public MinTarget MinTarget { get; set; } = new(TargetMode.RiskReward, 2, 5);
    public SizeMode SizeMode { get; set; } = SizeMode.Size;
}

/// <summary>Which of the four equivalent SL/TP field views (Preis/Pips/Betrag/Konto %) OrderPanel actually
/// renders - ONE shared setting for both Stop Loss and Take Profit (toggling a field always shows/hides its
/// entire row, label included, for both sides at once - there is no independent per-side visibility).
/// Settable (not init-only) so the Regel-Dialog's "Anzeige"-tab can two-way-bind checkboxes directly, same
/// reasoning as RuleSet.</summary>
public class OrderPanelFieldVisibility
{
    public bool ShowPrice { get; set; } = true;
    public bool ShowPips { get; set; } = true;
    public bool ShowMoney { get; set; } = true;
    public bool ShowAccountPercent { get; set; } = true;
}

/// <summary>The order currently being configured - mutable so the UI can bind directly to it and so an
/// OrderCheck's Fix delegate can correct it in place.</summary>
public class OrderDraft
{
    public OrderSide Side { get; set; } = OrderSide.Buy;
    public OrderPanelOrderType OrderType { get; set; } = OrderPanelOrderType.Market;

    /// <summary>Limit/Stop price - ignored for Market orders (entry is derived from bid/ask instead).</summary>
    public double? Price { get; set; }

    /// <summary>Authoritative only when RuleSet.SizeMode is Size - otherwise an OrderCalculator output the
    /// UI should render read-only.</summary>
    public double SlPrice { get; set; }

    public double TpPrice { get; set; }

    /// <summary>Authoritative only when RuleSet.SizeMode is StopLoss - otherwise an OrderCalculator output.</summary>
    public double Lots { get; set; }

    public double Leverage { get; set; } = 1;
}

/// <summary>One risk-rule result - Fix is null when the rule already passes, or when (per README.md's
/// "Kosten übersteigen dein Guthaben" rule) there's no single unambiguous auto-correction to apply.</summary>
public record OrderCheck(string Id, bool Ok, string Label, string Detail, Action<OrderDraft>? Fix = null);

/// <summary>Everything OrderPanel/RuleBoard render, computed fresh from an OrderDraft - no calculation logic
/// lives in the UI layer, only formatting (see PROMPTS.md Prompt 2).</summary>
public record OrderEvaluation(
    double Entry,
    double RiskAmount,
    double SlPrice,
    double SlDist,
    int SlPips,
    double Units,
    double Lots,
    double Notional,
    double Leverage,
    double Margin,
    double TpDist,
    int TpPips,
    double Rr,
    double ProfitPct,
    double Gain,
    double GainPctOfAccount,
    double LossAmount,
    double LossPctOfAccount,
    double RequiredTp,
    IReadOnlyList<OrderCheck> Checks,
    bool Blocked,
    IReadOnlyList<string> BlockReasons);
