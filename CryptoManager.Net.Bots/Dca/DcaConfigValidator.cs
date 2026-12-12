using System.Globalization;
using System.Text.Json.Nodes;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Gates;
using CryptoManager.Net.Bots.Parameters;

namespace CryptoManager.Net.Bots.Dca;

public enum ValidationSeverity
{
    /// <summary>Blocks backtest and start.</summary>
    Error,

    /// <summary>Shown, but does not block.</summary>
    Warning
}

/// <summary>A one-click correction - pure data plus a function from the current config to the corrected one
/// (same idea as OrderPanel's <c>OrderCheck.Fix</c>, but on immutable configs).</summary>
public sealed record ConfigFix(string Description, Func<DcaBotConfig, DcaBotConfig> Apply);

/// <param name="Code">Rule code V01..V12 (Userstories §3) - shared by UI, server and optimizer.</param>
/// <param name="Message">German, user-facing.</param>
/// <param name="Fixes">Zero or more one-click corrections (V02 offers two: fewer orders or more margin).</param>
public sealed record ValidationIssue(string Code, ValidationSeverity Severity, string Message, IReadOnlyList<ConfigFix> Fixes)
{
    public ValidationIssue(string code, ValidationSeverity severity, string message)
        : this(code, severity, message, [])
    {
    }
}

/// <summary>
/// Account information for the stage-2 rules V09-V12 (server side). Reserved here so the validator's signature does
/// not change in stage 2 - nothing in it is evaluated yet.
/// </summary>
public sealed record DcaAccountSnapshot
{
    /// <summary>V09: name of another active bot on the same account + symbol.</summary>
    public string? ActiveBotOnSymbol { get; init; }

    /// <summary>V10: name of a Copytrading group / Signal link that uses this account.</summary>
    public string? BlockingUsage { get; init; }

    /// <summary>V11: available futures margin of the account.</summary>
    public decimal? AvailableMargin { get; init; }

    /// <summary>V12: whether the symbol is (or can be switched to) one-way position mode.</summary>
    public bool? OneWayModePossible { get; init; }

    /// <summary>V12: the account's margin mode (account-wide on Bybit UTA).</summary>
    public MarginMode? AccountMarginMode { get; init; }
}

public sealed record DcaValidationContext
{
    public static DcaValidationContext Default { get; } = new();

    /// <summary>V04: the estimated liquidation price must lie at least this many percent beyond the last order.</summary>
    public decimal LiquidationBufferPct { get; init; } = 1.0m;

    /// <summary>Equity backing a cross-margin position; null = the config's initial margin.</summary>
    public decimal? CrossAccountEquity { get; init; }

    /// <summary>Stage 2 only (V09-V12) - not evaluated yet.</summary>
    public DcaAccountSnapshot? Account { get; init; }

    /// <summary>
    /// Host capability (I2): the host feeds the engine indicator features (an <c>IndicatorMarketContextProvider</c>).
    /// Without it, entry conditions on indicators are a V01 error - they would block every start. The app sets it;
    /// the server only once its runner feeds the provider (ARCHITEKTUR §8, P9/P11).
    /// </summary>
    public bool IndicatorsAvailable { get; init; }
}

/// <summary>Plan (null when the config cannot even be planned) plus all validation issues.</summary>
public sealed record DcaEvaluation(DcaPlan? Plan, IReadOnlyList<ValidationIssue> Issues)
{
    public bool HasErrors => Issues.Any(i => i.Severity == ValidationSeverity.Error);

    /// <summary>Bitsgap's "Durchführbar" (config side): a plan exists and nothing blocks.</summary>
    public bool IsFeasible => Plan != null && !HasErrors;
}

/// <summary>
/// Validation rules V01-V08 (Userstories §3). V09-V12 are stage-2 server rules and not evaluated here. Errors block
/// backtest and start, warnings don't. Every issue carries its rule code so UI, server and optimizer agree.
/// </summary>
public static class DcaConfigValidator
{
    private const decimal HighLeverageWarningThreshold = 10m;
    private const decimal MartingaleWarningThreshold = 2m;
    private static readonly CultureInfo Display = CultureInfo.GetCultureInfo("de-CH");

    /// <summary>Plans (when possible) and validates in one go - the entry point for the UI/editor.</summary>
    public static DcaEvaluation Evaluate(DcaBotConfig config, decimal referencePrice, SymbolTradingRules rules, DcaValidationContext? context = null)
    {
        context ??= DcaValidationContext.Default;
        // Only what acts is checked - a switched-off block keeps its settings unchecked (DCA-16).
        config = DcaDynamics.Effective(config);
        var plan = CanPlan(config, referencePrice) ? DcaPlanner.Plan(config, referencePrice, rules, context.CrossAccountEquity) : null;

        var issues = new List<ValidationIssue>();
        if (referencePrice <= 0)
        {
            issues.Add(new ValidationIssue("V01", ValidationSeverity.Error, "Kein gültiger aktueller Preis für das Währungspaar vorhanden."));
        }

        issues.AddRange(Validate(config, plan, rules, context));
        return new DcaEvaluation(plan, issues);
    }

    /// <param name="plan">The plan of <paramref name="config"/>, or null if it could not be planned - then only the
    /// config-level rules run.</param>
    public static IReadOnlyList<ValidationIssue> Validate(DcaBotConfig config, DcaPlan? plan, SymbolTradingRules rules, DcaValidationContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(rules);
        context ??= DcaValidationContext.Default;

        var issues = new List<ValidationIssue>();
        CheckRangesAndStructure(config, issues);                 // V01
        CheckEntryGates(config, context, issues);                // V01 (I2)
        CheckAveragingCondition(config, context, issues);        // V01 (I3)
        CheckImpulseTrailing(config, context, issues);           // V01 (DCA-17)
        CheckReentry(config, context, issues);                   // V01 (DCA-18)
        CheckLevelTakeProfit(config, rules, context, issues);    // V01 (DCA-21)
        CheckLevelStopLoss(config, plan, context, issues);       // V01 (DCA-22)
        CheckLevelRetest(config, context, issues);               // V01 (DCA-24)
        if (plan != null)
        {
            CheckMinimumOrderSize(config, plan, rules, context, issues); // V02
        }

        CheckLeverage(config, rules, issues);                    // V03
        if (plan != null)
        {
            CheckLiquidation(config, plan, rules, context, issues);  // V04
            // DCA-22: a level stop is chosen at the cycle start, before the liquidation - V05 only for the percentage fallback.
            if (config.Dynamics?.LevelStopLoss is not { Fallback: LevelFallback.NoStart })
            {
                CheckStopLoss(config, plan, rules, issues);          // V05
            }
        }

        CheckPriceRange(config, plan, issues);                   // V06
        CheckTakeProfitCoversFees(config, rules, issues);        // V07
        CheckMartingale(config, issues);                         // V08
        return issues;
    }

    private static bool CanPlan(DcaBotConfig config, decimal referencePrice)
        => referencePrice > 0
           && config.Leverage > 0
           && config.Averaging.Count >= 0
           && DcaLadder.CoveragePct(config.Averaging.StepPct, config.Averaging.StepMultiplier, config.Averaging.Count) < DcaLadder.MaxCoveragePct;

    // ---- V01: ranges (from the parameter catalog) and structure ----

    private static void CheckRangesAndStructure(DcaBotConfig config, List<ValidationIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(config.Exchange) || string.IsNullOrWhiteSpace(config.Symbol))
        {
            issues.Add(Error("V01", "Börse und Währungspaar müssen gesetzt sein."));
        }

        var json = JsonNode.Parse(DcaConfigSchema.ToCanonicalJson(config));
        foreach (var descriptor in DcaParameterCatalog.All.Concat(DcaParameterCatalog.Dynamics).Where(d => d.IsNumeric))
        {
            if (GetNode(json, descriptor.Path) is not JsonValue node)
            {
                continue; // switched-off optional field (or mode-specific field not in use)
            }

            var value = node.GetValue<decimal>();
            if ((descriptor.Min is { } min && value < min) || (descriptor.Max is { } max && value > max))
            {
                issues.Add(Error("V01",
                    $"{descriptor.DisplayName}: {Format(value)} liegt außerhalb des erlaubten Bereichs {Format(descriptor.Min)} – {Format(descriptor.Max)}."));
            }
        }

        var averaging = config.Averaging;
        if (averaging.Count > 0 && averaging.MaxActive > averaging.Count)
        {
            var count = averaging.Count;
            issues.Add(Error("V01", $"Das Limit aktiver Orders ({averaging.MaxActive}) ist größer als die Anzahl mittelwertbildender Orders ({count}).",
                Fix($"Limit aktiver Orders auf {count} setzen", c => c with { Averaging = c.Averaging with { MaxActive = c.Averaging.Count } })));
        }

        var coverage = DcaLadder.CoveragePct(averaging.StepPct, averaging.StepMultiplier, averaging.Count);
        if (coverage >= DcaLadder.MaxCoveragePct)
        {
            issues.Add(Error("V01", $"Die letzte mittelwertbildende Order läge {Format(coverage)} % vom Basispreis entfernt (maximal unter {Format(DcaLadder.MaxCoveragePct)} %)."));
        }

        var tp = config.TakeProfit;
        if (tp.Mode == TakeProfitMode.Trailing)
        {
            if (tp.TrailingActivationPct == null || tp.TrailingDeviationPct == null)
            {
                issues.Add(Error("V01", "Trailing Take Profit braucht Auslöser und Preisabweichung."));
            }
            else if (tp.TrailingDeviationPct >= tp.TrailingActivationPct)
            {
                issues.Add(Error("V01", "Die Preisabweichung des Trailing Take Profits muss kleiner als der Auslöser sein."));
            }
        }

    }

    // ---- V01 (I2): entry conditions on indicators ----

    private static void CheckEntryGates(DcaBotConfig config, DcaValidationContext context, List<ValidationIssue> issues)
    {
        if (config.EntryGates.Count == 0)
        {
            return;
        }

        if (config.EntryGates.Count > IndicatorGates.MaxGates)
        {
            issues.Add(Error("V01", $"Höchstens {IndicatorGates.MaxGates} Einstiegsbedingungen ({config.EntryGates.Count} gesetzt)."));
        }

        var indicatorGates = 0;
        for (var i = 0; i < config.EntryGates.Count; i++)
        {
            var gate = config.EntryGates[i];
            if (!IndicatorGates.IsIndicatorGate(gate))
            {
                issues.Add(Error("V01", $"Unbekannter Gate-Typ „{gate.Kind}“."));
                continue;
            }

            indicatorGates++;
            if (IndicatorGates.TryParse(gate, out var errors) == null)
            {
                issues.Add(Error("V01", $"Einstiegsbedingung {i + 1}: {string.Join(" ", errors)}"));
            }
        }

        if (indicatorGates > 0 && !context.IndicatorsAvailable)
        {
            issues.Add(Error("V01", "Einstiegsbedingungen mit Indikatoren werden hier noch nicht unterstützt – ohne Indikator-Daten würde der Bot nie starten."));
        }
    }

    // ---- V01 (I3): averaging condition ----

    private static void CheckAveragingCondition(DcaBotConfig config, DcaValidationContext context, List<ValidationIssue> issues)
    {
        if (config.Averaging.Condition is not { } condition)
        {
            return;
        }

        if (!IndicatorGates.IsIndicatorGate(condition.Gate))
        {
            issues.Add(Error("V01", $"Nachkauf-Bedingung: unbekannter Typ „{condition.Gate.Kind}“."));
        }
        else if (IndicatorGates.TryParse(condition.Gate, out var errors) == null)
        {
            issues.Add(Error("V01", $"Nachkauf-Bedingung: {string.Join(" ", errors)}"));
        }

        if (config.Averaging.Count == 0)
        {
            issues.Add(Error("V01", "Eine Nachkauf-Bedingung braucht mittelwertbildende Orders.",
                Fix("Nachkauf-Bedingung entfernen", c => c with { Averaging = c.Averaging with { Condition = null } })));
        }

        if (!context.IndicatorsAvailable)
        {
            issues.Add(Error("V01", "Nachkauf-Bedingungen mit Indikatoren werden hier noch nicht unterstützt – ohne Indikator-Daten würde der Bot nie nachkaufen."));
        }
    }

    // ---- V01 (DCA-17): impulse trailing at the take profit ----

    private static void CheckImpulseTrailing(DcaBotConfig config, DcaValidationContext context, List<ValidationIssue> issues)
    {
        if (config.Dynamics?.ImpulseTrailing is not { } impulse)
        {
            return; // off or switched off - the validator sees the effective configuration
        }

        if (config.TakeProfit.Mode == TakeProfitMode.Trailing)
        {
            issues.Add(Error("V01", "Impuls-Trailing am TP braucht den regulären Take Profit – der Trailing Take Profit trailt schon in jedem Zyklus.",
                Fix("Take Profit auf Regulär stellen", c => c with
                {
                    TakeProfit = c.TakeProfit with { Mode = TakeProfitMode.Regular, TrailingActivationPct = null, TrailingDeviationPct = null }
                })));
        }

        if (impulse.Condition == null && impulse.FadePct >= impulse.RisePct)
        {
            issues.Add(Error("V01",
                $"Impuls-Trailing: „Impuls vorbei unter“ ({Format(impulse.FadePct)} %) muss kleiner sein als „Impuls ab“ ({Format(impulse.RisePct)} %)."));
        }

        if (impulse.FloorBufferPct >= config.TakeProfit.Pct)
        {
            issues.Add(Error("V01",
                $"Impuls-Trailing: Der Puffer des Bodens ({Format(impulse.FloorBufferPct)} %) muss kleiner sein als der Take Profit ({Format(config.TakeProfit.Pct)} %) – sonst sichert der Boden keinen Gewinn."));
        }

        if (impulse.Condition is { } condition)
        {
            if (!IndicatorGates.IsIndicatorGate(condition))
            {
                issues.Add(Error("V01", $"Impuls-Bedingung: unbekannter Typ „{condition.Kind}“."));
            }
            else if (IndicatorGates.TryParse(condition, out var errors) == null)
            {
                issues.Add(Error("V01", $"Impuls-Bedingung: {string.Join(" ", errors)}"));
            }

            if (!context.IndicatorsAvailable)
            {
                issues.Add(Error("V01", "Impuls-Bedingungen mit Indikatoren werden hier noch nicht unterstützt – ohne Indikator-Daten gäbe es nie einen Impuls."));
            }
        }
    }

    // ---- V01 (DCA-18): reentry after a pullback ----

    private static void CheckReentry(DcaBotConfig config, DcaValidationContext context, List<ValidationIssue> issues)
    {
        if (config.Dynamics?.Reentry is not { } reentry)
        {
            return;
        }

        if (reentry.ReversalCondition is { } condition)
        {
            if (!IndicatorGates.IsIndicatorGate(condition))
            {
                issues.Add(Error("V01", $"Wiedereinstieg, Drehung: unbekannter Typ „{condition.Kind}“."));
            }
            else if (IndicatorGates.TryParse(condition, out var errors) == null)
            {
                issues.Add(Error("V01", $"Wiedereinstieg, Drehung: {string.Join(" ", errors)}"));
            }

            if (!context.IndicatorsAvailable)
            {
                issues.Add(Error("V01", "Wiedereinstieg mit Indikator-Bedingung wird hier noch nicht unterstützt – ohne Indikator-Daten gäbe es nie eine Drehung."));
            }
        }
        else if (reentry.ReversalPct >= reentry.PullbackPct)
        {
            issues.Add(Error("V01",
                $"Wiedereinstieg: Die Drehung ({Format(reentry.ReversalPct)} %) muss kleiner sein als der Rücksetzer ({Format(reentry.PullbackPct)} %) – sonst läge der Einstieg über dem Verkaufspreis."));
        }
    }

    // ---- V01 (DCA-21): take profit at a level ----

    private static void CheckLevelTakeProfit(DcaBotConfig config, SymbolTradingRules rules, DcaValidationContext context, List<ValidationIssue> issues)
    {
        if (config.Dynamics?.LevelTakeProfit is not { } levelTp)
        {
            return;
        }

        if (levelTp.Families.Count == 0)
        {
            issues.Add(Error("V01", "TP am Level: Mindestens eine Level-Familie muss gewählt sein."));
        }

        if (!config.StopLoss.Enabled)
        {
            issues.Add(Error("V01", "TP am Level braucht den Stop Loss – das RR rechnet mit dem Abstand zum Stop (Gewinn / Risiko).",
                Fix("Stop Loss einschalten", c => c with { StopLoss = c.StopLoss with { Enabled = true } })));
        }

        if (config.TakeProfit.Mode == TakeProfitMode.Trailing)
        {
            issues.Add(Error("V01", "TP am Level braucht den regulären Take Profit – der Trailing Take Profit hat ein eigenes Ziel.",
                Fix("Take Profit auf Regulär stellen", c => c with
                {
                    TakeProfit = c.TakeProfit with { Mode = TakeProfitMode.Regular, TrailingActivationPct = null, TrailingDeviationPct = null }
                })));
        }

        if (levelTp.MinPct >= levelTp.MaxPct)
        {
            issues.Add(Error("V01", $"TP am Level: Der Mindestabstand ({Format(levelTp.MinPct)} %) muss kleiner sein als der Höchstabstand ({Format(levelTp.MaxPct)} %)."));
        }

        var entryRate = config.BaseOrder.OrderType == DcaOrderType.Limit ? rules.MakerFeeRate : rules.TakerFeeRate;
        var exitRate = config.TakeProfit.OrderType == DcaOrderType.Limit ? rules.MakerFeeRate : rules.TakerFeeRate;
        var roundTripFeePct = (entryRate + exitRate) * 100;
        if (levelTp.MinPct <= roundTripFeePct)
        {
            var minimum = DecimalRounding.FloorToStep(roundTripFeePct, 0.01m) + 0.01m;
            issues.Add(Error("V01",
                $"TP am Level: Der Mindestabstand ({Format(levelTp.MinPct)} %) deckt die Gebühren für Ein- und Ausstieg ({Format(roundTripFeePct)} %) nicht.",
                Fix($"Mindestabstand auf {Format(minimum)} % setzen", c => c with
                {
                    Dynamics = c.Dynamics! with { LevelTakeProfit = c.Dynamics.LevelTakeProfit! with { MinPct = minimum } }
                })));
        }

        if (!context.IndicatorsAvailable)
        {
            issues.Add(Error("V01", "TP am Level wird hier noch nicht unterstützt – ohne Indikator-Daten gibt es keine Levels."));
        }
    }

    // ---- V01 (DCA-22): stop loss at a level and break-even ----

    private static void CheckLevelStopLoss(DcaBotConfig config, DcaPlan? plan, DcaValidationContext context, List<ValidationIssue> issues)
    {
        if (config.Dynamics?.LevelStopLoss is not { } levelSl)
        {
            return;
        }

        if (levelSl.Families.Count == 0)
        {
            issues.Add(Error("V01", "SL am Level: Mindestens eine Level-Familie muss gewählt sein."));
        }

        if (!config.StopLoss.Enabled || config.StopLoss.Mode != StopLossMode.Regular)
        {
            issues.Add(Error("V01", "SL am Level braucht den Stop Loss „Regulär“ – sein Prozentwert gilt, wenn kein Level passt.",
                Fix("Stop Loss regulär einschalten", c => c with { StopLoss = c.StopLoss with { Enabled = true, Mode = StopLossMode.Regular } })));
        }

        if (levelSl.BufferPct <= 0)
        {
            issues.Add(Error("V01", "SL am Level: Der Puffer hinter dem Level muss größer als 0 sein – sonst löst der Stop am Level selbst aus."));
        }

        if (levelSl.BreakEven is { Enabled: true } breakEven && breakEven.TriggerRr <= 0)
        {
            issues.Add(Error("V01", "SL am Level: Der Einstand braucht einen Auslöser über RR 0."));
        }

        if (levelSl.Ladder == LevelLadder.ToLevel)
        {
            if (config.Averaging.Count <= 0)
            {
                issues.Add(Error("V01", "SL am Level: „Leiter bis zum Level“ braucht mittelwertbildende Orders.",
                    Fix("Feste Leiter", c => c with { Dynamics = c.Dynamics! with { LevelStopLoss = c.Dynamics.LevelStopLoss! with { Ladder = LevelLadder.Fixed } } })));
            }

            if (levelSl.LadderMinPct <= 0 || levelSl.LadderMinPct >= levelSl.MaxPct)
            {
                issues.Add(Error("V01",
                    $"SL am Level: Die Mindestabdeckung der Leiter ({Format(levelSl.LadderMinPct)} %) muss über 0 und unter dem Höchstabstand ({Format(levelSl.MaxPct)} %) liegen."));
            }
        }

        var isLong = config.Direction == TradeDirection.Long;
        if (plan is { LastOrder.LiquidationPrice: { } liquidation })
        {
            var farthest = plan.MaxWeightedAveragePrice * (1 - (isLong ? 1 : -1) * levelSl.MaxPct / 100);
            if (isLong ? farthest <= liquidation : farthest >= liquidation)
            {
                var limit = Math.Floor(Math.Abs(plan.MaxWeightedAveragePrice - liquidation) / plan.MaxWeightedAveragePrice * 1000) / 10 - 0.1m;
                issues.Add(Warning("V01",
                    $"SL am Level: Der Höchstabstand ({Format(levelSl.MaxPct)} %) reicht hinter die Liquidation – Levels dahinter zählen nicht.",
                    Fix($"Höchstabstand auf {Format(limit)} % setzen", c => c with
                    {
                        Dynamics = c.Dynamics! with { LevelStopLoss = c.Dynamics.LevelStopLoss! with { MaxPct = limit } }
                    })));
            }
        }

        if (!context.IndicatorsAvailable)
        {
            issues.Add(Error("V01", "SL am Level wird hier noch nicht unterstützt – ohne Indikator-Daten gibt es keine Levels."));
        }
    }

    // ---- V01 (DCA-24): start after a level retest ----

    private static void CheckLevelRetest(DcaBotConfig config, DcaValidationContext context, List<ValidationIssue> issues)
    {
        if (config.Dynamics?.LevelRetest is not { } retest)
        {
            return;
        }

        if (retest.Families.Count == 0)
        {
            issues.Add(Error("V01", "Level-Retest: Mindestens eine Level-Familie muss gewählt sein."));
        }

        if (retest.ValidCandles <= 0)
        {
            issues.Add(Error("V01", "Level-Retest: Der Retest braucht ein Zeitfenster von mindestens einer Kerze."));
        }

        if (retest.TolerancePct < 0 || retest.ImpulsePct is <= 0 || retest.ImpulseWindowMinutes <= 0)
        {
            issues.Add(Error("V01", "Level-Retest: Toleranz, Impuls und Impuls-Fenster dürfen nicht negativ sein (Impuls und Fenster über 0)."));
        }

        if (!context.IndicatorsAvailable)
        {
            issues.Add(Error("V01", "Level-Retest wird hier noch nicht unterstützt – ohne Indikator-Daten gibt es keine Levels."));
        }
    }

    // ---- V02: every order reaches the exchange's minimum size after rounding ----

    private static void CheckMinimumOrderSize(DcaBotConfig config, DcaPlan plan, SymbolTradingRules rules, DcaValidationContext context, List<ValidationIssue> issues)
    {
        if (IsBelowMinimum(plan.BaseOrder, rules))
        {
            var required = RequiredBaseMargin(plan, rules);
            issues.Add(Error("V02",
                $"Die Basisorder unterschreitet nach Rundung die Mindestordergröße der Börse (Menge {Format(plan.BaseOrder.Quantity)}, mind. {Format(rules.MinQty)} bzw. {Format(rules.MinNotional)} USDT).",
                Fix($"Betrag Basisorder auf {Format(required)} USDT erhöhen", c => c with { BaseOrder = c.BaseOrder with { Margin = required } })));
        }

        var tooSmall = plan.Orders.Skip(1).Where(o => IsBelowMinimum(o, rules)).Select(o => o.Index).ToList();
        if (tooSmall.Count == 0)
        {
            return;
        }

        var fixes = new List<ConfigFix>();
        var reducedCount = FindAveragingCountWithoutMinimumViolation(config, plan.AnchorPrice, rules, context);
        if (reducedCount is { } n)
        {
            fixes.Add(Fix($"Anzahl mittelwertb. Orders auf {n} reduzieren",
                c => c with { Averaging = c.Averaging with { Count = n, MaxActive = Math.Min(c.Averaging.MaxActive, n) } }));
        }

        var requiredAveragingMargin = RequiredAveragingMargin(config, plan, rules);
        fixes.Add(Fix($"Betrag mittelwertb. Orders auf {Format(requiredAveragingMargin)} USDT erhöhen",
            c => c with { Averaging = c.Averaging with { Margin = requiredAveragingMargin } }));

        issues.Add(new ValidationIssue("V02", ValidationSeverity.Error,
            $"{DescribeOrders(tooSmall)} unterschreitet nach Rundung die Mindestordergröße der Börse (mind. {Format(rules.MinQty)} bzw. {Format(rules.MinNotional)} USDT).",
            fixes));
    }

    private static bool IsBelowMinimum(PlannedOrder order, SymbolTradingRules rules)
        => order.Quantity <= 0 || order.Quantity < rules.MinQty || order.Notional < rules.MinNotional;

    /// <summary>Smallest quantity on the step grid that satisfies both MinQty and MinNotional at <paramref name="price"/>.</summary>
    private static decimal RequiredQuantity(decimal price, SymbolTradingRules rules)
    {
        var required = Math.Max(rules.MinQty, rules.MinNotional / price);
        var onGrid = DecimalRounding.CeilToStep(required, rules.QtyStep);
        return onGrid > 0 ? onGrid : rules.QtyStep;
    }

    /// <summary>Never below the catalog's own minimum - a fix must not trade a V02 error for a V01 error (relevant
    /// for very cheap coins, where the exchange minimum is worth less than 1 USDT of margin).</summary>
    private static decimal RequiredBaseMargin(DcaPlan plan, SymbolTradingRules rules)
        => Math.Max(
            DecimalRounding.CeilToStep(RequiredQuantity(plan.AnchorPrice, rules) * plan.AnchorPrice / plan.Leverage, 0.01m),
            DcaParameterCatalog.Get("baseOrder.margin").Min ?? 0m);

    /// <summary>Total averaging margin such that EVERY averaging order reaches the minimum - not only MO 1: for a Short
    /// with amount multiplier 1 the later orders (higher prices) get the smallest quantities.</summary>
    private static decimal RequiredAveragingMargin(DcaBotConfig config, DcaPlan plan, SymbolTradingRules rules)
    {
        var sum = DcaLadder.GeometricSum(config.Averaging.AmountMultiplier, config.Averaging.Count);
        decimal required = 0;
        decimal weight = 1;
        foreach (var order in plan.Orders.Skip(1))
        {
            var orderMargin = RequiredQuantity(order.Price, rules) * order.Price / plan.Leverage;
            required = Math.Max(required, orderMargin / weight * sum);
            weight *= config.Averaging.AmountMultiplier;
        }

        return DecimalRounding.CeilToStep(required, 0.01m);
    }

    private static int? FindAveragingCountWithoutMinimumViolation(DcaBotConfig config, decimal referencePrice, SymbolTradingRules rules, DcaValidationContext context)
    {
        for (var n = config.Averaging.Count - 1; n >= 1; n--)
        {
            var candidate = config with { Averaging = config.Averaging with { Count = n, MaxActive = Math.Min(config.Averaging.MaxActive, n) } };
            var plan = DcaPlanner.Plan(candidate, referencePrice, rules, context.CrossAccountEquity);
            if (!plan.Orders.Skip(1).Any(o => IsBelowMinimum(o, rules)))
            {
                return n;
            }
        }

        return null;
    }

    // ---- V03: leverage vs. symbol maximum ----

    private static void CheckLeverage(DcaBotConfig config, SymbolTradingRules rules, List<ValidationIssue> issues)
    {
        if (rules.MaxLeverage is not { } maxLeverage)
        {
            issues.Add(Warning("V03", "Der maximale Hebel des Symbols ist unbekannt – der Hebel kann nicht geprüft werden."));
        }
        else if (config.Leverage > maxLeverage)
        {
            issues.Add(Error("V03", $"Hebel {Format(config.Leverage)}x ist höher als das Maximum des Symbols ({Format(maxLeverage)}x).",
                Fix($"Hebel auf {Format(maxLeverage)}x setzen", c => c with { Leverage = maxLeverage })));
            return;
        }

        if (config.Leverage > HighLeverageWarningThreshold)
        {
            issues.Add(Warning("V03", $"Hebel über {Format(HighLeverageWarningThreshold)}x bringt den Liquidationspreis sehr nahe an die Order-Leiter."));
        }
    }

    // ---- V04: liquidation (all averaging orders filled) must lie beyond the last order, with buffer ----

    private static void CheckLiquidation(DcaBotConfig config, DcaPlan plan, SymbolTradingRules rules, DcaValidationContext context, List<ValidationIssue> issues)
    {
        if (LiquidationIsSafe(plan, context.LiquidationBufferPct))
        {
            return;
        }

        var severity = config.MarginMode == MarginMode.Isolated ? ValidationSeverity.Error : ValidationSeverity.Warning;
        var lastName = plan.LastOrder.Role == PlannedOrderRole.Base ? "der Basisorder" : $"der letzten mittelwertb. Order (MO {plan.LastOrder.Index})";
        var message = $"Der geschätzte Liquidationspreis ({FormatPrice(plan.LastOrder.LiquidationPrice, rules)}) liegt weniger als {Format(context.LiquidationBufferPct)} % hinter {lastName} ({FormatPrice(plan.LastOrder.Price, rules)}).";

        var fixes = new List<ConfigFix>();
        if (FindSafeLeverage(config, plan.AnchorPrice, rules, context) is { } safeLeverage)
        {
            fixes.Add(Fix($"Hebel auf {Format(safeLeverage)}x reduzieren", c => c with { Leverage = safeLeverage }));
        }

        issues.Add(new ValidationIssue("V04", severity, message, fixes));
    }

    private static bool LiquidationIsSafe(DcaPlan plan, decimal bufferPct)
    {
        if (plan.LastOrder.LiquidationPrice is not { } liquidation)
        {
            return true; // no position at all - V02 already reports that
        }

        var lastPrice = plan.LastOrder.Price;
        return plan.Direction == TradeDirection.Long
            ? liquidation < lastPrice * (1 - bufferPct / 100)
            : liquidation > lastPrice * (1 + bufferPct / 100);
    }

    /// <summary>Highest whole-number leverage below the current one that passes V04, or null.</summary>
    private static decimal? FindSafeLeverage(DcaBotConfig config, decimal referencePrice, SymbolTradingRules rules, DcaValidationContext context)
    {
        var start = Math.Floor(config.Leverage) == config.Leverage ? config.Leverage - 1 : Math.Floor(config.Leverage);
        for (var leverage = start; leverage >= 1; leverage--)
        {
            var plan = DcaPlanner.Plan(config with { Leverage = leverage }, referencePrice, rules, context.CrossAccountEquity);
            if (LiquidationIsSafe(plan, context.LiquidationBufferPct))
            {
                return leverage;
            }
        }

        return null;
    }

    // ---- V05: stop loss before liquidation (error) and not in front of averaging orders (warning) ----

    private static void CheckStopLoss(DcaBotConfig config, DcaPlan plan, SymbolTradingRules rules, List<ValidationIssue> issues)
    {
        if (!config.StopLoss.Enabled)
        {
            return;
        }

        var isLong = plan.Direction == TradeDirection.Long;
        foreach (var order in plan.Orders)
        {
            if (order.StopLossPriceAfter is not { } stopLoss || order.LiquidationPrice is not { } liquidation)
            {
                continue;
            }

            if (isLong ? stopLoss <= liquidation : stopLoss >= liquidation)
            {
                issues.Add(Error("V05",
                    $"Der Stop Loss ({FormatPrice(stopLoss, rules)}) liegt hinter dem geschätzten Liquidationspreis ({FormatPrice(liquidation, rules)}) nach {DescribeStage(order)} – die Position würde vorher liquidiert."));
                break;
            }
        }

        var unreachable = new List<int>();
        for (var i = 1; i < plan.Orders.Count; i++)
        {
            if (plan.Orders[i - 1].StopLossPriceAfter is not { } previousStop)
            {
                continue;
            }

            var price = plan.Orders[i].Price;
            if (isLong ? price <= previousStop : price >= previousStop)
            {
                unreachable.Add(i);
            }
        }

        if (unreachable.Count > 0)
        {
            issues.Add(Warning("V05", $"{DescribeOrders(unreachable)} liegt hinter dem Stop Loss und wird nie gefüllt."));
        }
    }

    // ---- V06: min/max price range ----

    private static void CheckPriceRange(DcaBotConfig config, DcaPlan? plan, List<ValidationIssue> issues)
    {
        var min = config.Risk.MinPrice;
        var max = config.Risk.MaxPrice;
        if (min is { } minPrice && max is { } maxPrice && minPrice >= maxPrice)
        {
            issues.Add(Error("V06", $"Der Min. Preis ({Format(minPrice)}) muss kleiner als der Max. Preis ({Format(maxPrice)}) sein."));
            return;
        }

        if (plan == null || (min == null && max == null))
        {
            return;
        }

        if ((min is { } lower && plan.AnchorPrice < lower) || (max is { } upper && plan.AnchorPrice > upper))
        {
            issues.Add(Warning("V06", $"Der aktuelle Preis ({Format(plan.AnchorPrice)}) liegt außerhalb der Preisspanne – der Bot würde keinen Zyklus starten."));
        }

        var outside = plan.Orders.Skip(1)
            .Where(o => (min is { } l && o.Price < l) || (max is { } u && o.Price > u))
            .Select(o => o.Index)
            .ToList();
        if (outside.Count > 0)
        {
            issues.Add(Warning("V06", $"{DescribeOrders(outside)} liegt außerhalb der Preisspanne und wird nicht platziert."));
        }
    }

    // ---- V07: take profit covers the round-trip fees ----

    private static void CheckTakeProfitCoversFees(DcaBotConfig config, SymbolTradingRules rules, List<ValidationIssue> issues)
    {
        var tp = config.TakeProfit;
        var entryRate = config.BaseOrder.OrderType == DcaOrderType.Limit ? rules.MakerFeeRate : rules.TakerFeeRate;
        var exitRate = tp.Mode == TakeProfitMode.Regular && tp.OrderType == DcaOrderType.Limit ? rules.MakerFeeRate : rules.TakerFeeRate;
        var roundTripFeePct = (entryRate + exitRate) * 100;

        var effectiveTakeProfitPct = tp.Mode == TakeProfitMode.Regular
            ? tp.Pct
            : (tp.TrailingActivationPct ?? 0) - (tp.TrailingDeviationPct ?? 0);

        if (effectiveTakeProfitPct > roundTripFeePct)
        {
            return;
        }

        var message = $"Der Take Profit ({Format(effectiveTakeProfitPct)} %) deckt die Gebühren für Ein- und Ausstieg ({Format(roundTripFeePct)} %) nicht.";
        if (tp.Mode != TakeProfitMode.Regular)
        {
            issues.Add(Warning("V07", message));
            return;
        }

        var minimum = DecimalRounding.FloorToStep(roundTripFeePct, 0.01m) + 0.01m;
        issues.Add(Warning("V07", message, Fix($"Take Profit auf {Format(minimum)} % setzen", c => c with { TakeProfit = c.TakeProfit with { Pct = minimum } })));
    }

    // ---- V08: martingale warning ----

    private static void CheckMartingale(DcaBotConfig config, List<ValidationIssue> issues)
    {
        if (config.Averaging.Count > 0 && config.Averaging.AmountMultiplier > MartingaleWarningThreshold)
        {
            issues.Add(Warning("V08",
                $"Betrags-Multiplikator {Format(config.Averaging.AmountMultiplier)} > {Format(MartingaleWarningThreshold)}: Die letzten Orders binden einen Großteil der Marge (Martingale-Risiko)."));
        }
    }

    // ---- helpers ----

    private static JsonNode? GetNode(JsonNode? root, string path)
    {
        var node = root;
        foreach (var segment in path.Split('.'))
        {
            node = (node as JsonObject)?[segment];
            if (node == null)
            {
                return null;
            }
        }

        return node;
    }

    private static string DescribeStage(PlannedOrder order)
        => order.Role == PlannedOrderRole.Base ? "der Basisorder" : $"MO {order.Index}";

    private static string DescribeOrders(IReadOnlyList<int> indexes)
        => indexes.Count == 1 ? $"MO {indexes[0]}" : $"MO {string.Join(", ", indexes)}";

    private static string Format(decimal? value)
        => value is { } v ? v.ToString("#,##0.########", Display) : "–";

    /// <summary>A price with the symbol's tick precision - the liquidation estimate otherwise shows 8 decimals
    /// ("74’254.69321945", seen live) that no exchange would ever quote.</summary>
    private static string FormatPrice(decimal? value, SymbolTradingRules rules)
    {
        if (value is not { } v || rules.TickSize <= 0)
        {
            return Format(value);
        }

        // Dividing by 1.000… drops trailing zeros (0.10 -> 0.1); the scale is then the tick's number of decimals.
        var decimals = (decimal.GetBits(rules.TickSize / 1.000000000000000000000000000000000m)[3] >> 16) & 0xFF;
        return Format(Math.Round(v, decimals, MidpointRounding.AwayFromZero));
    }

    private static ConfigFix Fix(string description, Func<DcaBotConfig, DcaBotConfig> apply) => new(description, apply);

    private static ValidationIssue Error(string code, string message, params ConfigFix[] fixes)
        => new(code, ValidationSeverity.Error, message, fixes);

    private static ValidationIssue Warning(string code, string message, params ConfigFix[] fixes)
        => new(code, ValidationSeverity.Warning, message, fixes);
}
