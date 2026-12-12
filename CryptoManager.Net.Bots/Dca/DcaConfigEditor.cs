using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Parameters;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>What the editor plans against: the current price (P₀ of the preview) and the symbol's trading rules.</summary>
public sealed record DcaEditorMarket(decimal ReferencePrice, SymbolTradingRules Rules);

/// <summary>
/// The configuration panel's state and all of its arithmetic (story DCA-5, AK 4: no computing in Razor). Every
/// operation replaces <see cref="Config"/> (it stays immutable), re-plans and re-validates synchronously, so after any
/// call <see cref="Evaluation"/> matches <see cref="Config"/>. The component only debounces input and renders.
/// </summary>
/// <remarks>
/// <para>Numeric input is clamped to the bounds of <see cref="DcaParameterCatalog"/> and rounded to its step, so the
/// panel can't produce a V01 range error - V01 stays for configs from elsewhere (imports, the server).</para>
/// <para>Nothing is corrected silently beyond that: a preset that runs into liquidation stays as it is and the
/// validator's fix ("Hebel auf X reduzieren") is offered via <see cref="ApplyFix"/>.</para>
/// </remarks>
public sealed class DcaConfigEditor
{
    /// <summary>Base share used when the margin is set while it was 0 (nothing to scale proportionally) - the
    /// documented default split 25/75.</summary>
    private const decimal DefaultBaseSharePct = 25m;

    private DcaBotConfig? _beforePreset;

    /// <param name="market">Null while price/rules are not loaded yet - then there is no <see cref="Evaluation"/>.</param>
    /// <param name="availableCapital">"Verfügbar für die Bot-Nutzung" - the slider's 100 %. Null disables the slider.</param>
    public DcaConfigEditor(DcaBotConfig config, DcaEditorMarket? market = null, decimal? availableCapital = null, DcaValidationContext? validation = null)
    {
        Config = config ?? throw new ArgumentNullException(nameof(config));
        Market = market;
        AvailableCapital = availableCapital;
        ValidationContext = validation ?? DcaValidationContext.Default;
        Evaluate();
    }

    public DcaBotConfig Config { get; private set; }

    public DcaEditorMarket? Market { get; private set; }

    public decimal? AvailableCapital { get; private set; }

    public DcaValidationContext ValidationContext { get; private set; }

    /// <summary>Plan + issues of <see cref="Config"/>; null while <see cref="Market"/> is unknown.</summary>
    public DcaEvaluation? Evaluation { get; private set; }

    public DcaPlan? Plan => Evaluation?.Plan;

    /// <summary>Config side of Bitsgap's "Durchführbar": planned and no validation error.</summary>
    public bool IsFeasible => Evaluation?.IsFeasible == true;

    /// <summary>Counts every change of config, market or capital - a cheap "did anything change" for the UI.</summary>
    public int Revision { get; private set; }

    public decimal InitialMargin => Config.InitialMargin;

    /// <summary>The slider position: initial margin in percent of <see cref="AvailableCapital"/> (can exceed 100).</summary>
    public decimal? MarginPercent => AvailableCapital is { } capital && capital > 0
        ? Math.Round(InitialMargin / capital * 100, 2, MidpointRounding.AwayFromZero)
        : null;

    public bool ExceedsAvailableCapital => AvailableCapital is { } capital && InitialMargin > capital;

    /// <summary>"GuV ≈ …" of the take profit section: the result if ALL orders filled and the TP is hit - Bitsgap's
    /// "Positionswert × TP-%" (gross) plus the net value after the estimated fees.</summary>
    public ProfitEstimate? TakeProfitEstimate => Plan?.LastOrder.ProfitAtTakeProfit;

    /// <summary>The preset applied last, until any other change.</summary>
    public string? ActivePresetKey { get; private set; }

    public bool CanUndoPreset => _beforePreset != null;

    // ------------------------------------------------------------------ market & capital

    /// <summary>Another symbol (from the panel or the chart): identity, rules and price change together.</summary>
    public void SetMarket(string exchange, string symbol, DcaEditorMarket? market)
    {
        Market = market;
        Commit(Config with { Exchange = exchange, Symbol = symbol }, keepPreset: true);
    }

    /// <summary>Live price update - the preview ladder follows the price.</summary>
    public void SetReferencePrice(decimal referencePrice)
    {
        if (Market == null || Market.ReferencePrice == referencePrice)
        {
            return;
        }

        Market = Market with { ReferencePrice = referencePrice };
        Revision++;
        Evaluate();
    }

    public void SetAvailableCapital(decimal? availableCapital)
    {
        AvailableCapital = availableCapital;
        Revision++;
    }

    /// <summary>The backtest assumption "Kontokapital" (null = the initial margin): the planner estimates the CROSS
    /// liquidation with it, so preview and V04 match what the backtest simulates. Isolated plans don't use it.</summary>
    public void SetAccountEquity(decimal? accountEquity)
    {
        var equity = accountEquity is > 0 ? accountEquity : null;
        if (ValidationContext.CrossAccountEquity == equity)
        {
            return;
        }

        ValidationContext = ValidationContext with { CrossAccountEquity = equity };
        Revision++;
        Evaluate();
    }

    // ------------------------------------------------------------------ margin

    /// <summary>"Anfängliche Marge": scales base and averaging margin PROPORTIONALLY (Userstories §3). Base margin
    /// is rounded to cents, the averaging margin takes the rest, so the sum is exactly the new margin.</summary>
    public void SetInitialMargin(decimal margin)
    {
        var minimum = DcaParameterCatalog.Get("baseOrder.margin").Min ?? 0m;
        margin = Math.Max(minimum, RoundToStep(margin, 0.01m));

        var current = Config.InitialMargin;
        var baseMargin = current > 0
            ? Math.Round(Config.BaseOrder.Margin * margin / current, 2, MidpointRounding.AwayFromZero)
            : Math.Round(margin * DefaultBaseSharePct / 100, 2, MidpointRounding.AwayFromZero);
        baseMargin = Math.Min(margin, Math.Max(minimum, baseMargin));

        Commit(Config with
        {
            BaseOrder = Config.BaseOrder with { Margin = baseMargin },
            Averaging = Config.Averaging with { Margin = margin - baseMargin }
        });
    }

    /// <summary>The slider: percent of <see cref="AvailableCapital"/>, rounded DOWN to cents (never more than
    /// available at 100 %).</summary>
    /// <exception cref="InvalidOperationException">No available capital known.</exception>
    public void SetMarginPercent(decimal percent)
    {
        if (AvailableCapital is not { } capital || capital <= 0)
        {
            throw new InvalidOperationException("Ohne verfügbares Kapital gibt es keinen Prozent-Regler.");
        }

        percent = Math.Clamp(percent, 0m, 100m);
        SetInitialMargin(DecimalRounding.FloorToStep(capital * percent / 100, 0.01m));
    }

    // ------------------------------------------------------------------ fields

    public void SetDirection(TradeDirection direction) => Commit(Config with { Direction = direction });

    public void SetMarginMode(MarginMode marginMode) => Commit(Config with { MarginMode = marginMode });

    /// <summary>
    /// Sets one numeric field by its catalog path, clamped to the catalog bounds and rounded to its step. Two
    /// fields follow along: changing the averaging count keeps "Limit aktiver Orders" at "all" if it was, and
    /// never above the new count; the limit itself can't exceed the count (range "1 … Anzahl").
    /// </summary>
    /// <exception cref="ArgumentException">Unknown or non-numeric path.</exception>
    public void SetNumber(string path, decimal value)
    {
        var clamped = Clamp(path, value);
        Commit(WithNumber(Config, path, clamped));
    }

    /// <summary>Switches an on/off field. Optional values get their catalog default when switched on; the price
    /// range starts 10 % above/below the current price (tick-rounded) - without a known price it stays off.</summary>
    /// <param name="path">"stopLoss.enabled", "risk.pumpDump.enabled", "risk.reinvestProfit",
    /// "risk.totalProfitTarget", "risk.maxTotalLoss", "risk.maxPrice", "risk.minPrice".</param>
    public void SetEnabled(string path, bool enabled)
    {
        var c = Config;
        var risk = c.Risk;
        var updated = path switch
        {
            "stopLoss.enabled" => c with { StopLoss = c.StopLoss with { Enabled = enabled } },
            "risk.pumpDump.enabled" => c with { Risk = risk with { PumpDump = risk.PumpDump with { Enabled = enabled } } },
            "risk.reinvestProfit" => c with { Risk = risk with { ReinvestProfit = enabled } },
            "risk.totalProfitTarget" => c with { Risk = risk with { TotalProfitTarget = enabled ? risk.TotalProfitTarget ?? DefaultThreshold("risk.totalProfitTarget.value") : null } },
            "risk.maxTotalLoss" => c with { Risk = risk with { MaxTotalLoss = enabled ? risk.MaxTotalLoss ?? DefaultThreshold("risk.maxTotalLoss.value") : null } },
            "risk.maxPrice" => c with { Risk = risk with { MaxPrice = enabled ? risk.MaxPrice ?? DefaultRangePrice(110m) : null } },
            "risk.minPrice" => c with { Risk = risk with { MinPrice = enabled ? risk.MinPrice ?? DefaultRangePrice(90m) : null } },
            "dynamics.enabled" => c with { Dynamics = (c.Dynamics ?? new DynamicsSettings()) with { Enabled = enabled } },
            "dynamics.impulseTrailing.enabled" => WithImpulseTrailing(c, i => i with { Enabled = enabled }),
            "dynamics.impulseTrailing.maxRideMinutes" => WithImpulseTrailing(c, i => i with
            {
                MaxRideMinutes = enabled ? i.MaxRideMinutes ?? (int)CatalogDefault("dynamics.impulseTrailing.maxRideMinutes") : null
            }),
            "dynamics.reentry.enabled" => WithReentry(c, r => r with { Enabled = enabled }),
            // The panel's "Nach Wartezeit normal starten": a time limit only matters with a start after it.
            "dynamics.reentry.maxWaitMinutes" => WithReentry(c, r => r with
            {
                MaxWaitMinutes = enabled ? r.MaxWaitMinutes ?? (int)CatalogDefault("dynamics.reentry.maxWaitMinutes") : null,
                OnTimeout = enabled ? ReentryTimeout.Start : ReentryTimeout.Wait
            }),
            "dynamics.levelTakeProfit.enabled" => WithLevelTakeProfit(c, l => l with { Enabled = enabled }),
            "dynamics.levelStopLoss.enabled" => WithLevelStopLoss(c, l => l with { Enabled = enabled }),
            "dynamics.levelStopLoss.breakEven.enabled" => WithLevelStopLoss(c, l => l with { BreakEven = l.BreakEven with { Enabled = enabled } }),
            "dynamics.levelRetest.enabled" => WithLevelRetest(c, r => r with { Enabled = enabled }),
            "dynamics.levelRetest.impulsePct" => WithLevelRetest(c, r => r with
            {
                ImpulsePct = enabled ? r.ImpulsePct ?? CatalogDefault("dynamics.levelRetest.impulsePct") : null
            }),
            _ => throw new ArgumentException($"'{path}' is not a switchable field.", nameof(path))
        };

        Commit(updated);
    }

    /// <summary>DCA-21: a level family ticked or unticked (kept in the panel's order).</summary>
    public void SetLevelFamily(Features.LevelFamily family, bool on)
        => Commit(WithLevelTakeProfit(Config, l => l with
        {
            Families = Features.LevelModel.All.Where(f => f == family ? on : l.Families.Contains(f)).ToList()
        }));

    /// <summary>DCA-21: what happens without a level.</summary>
    public void SetLevelFallback(LevelFallback fallback) => Commit(WithLevelTakeProfit(Config, l => l with { Fallback = fallback }));

    /// <summary>The level take profit block changed - created with its defaults (and the dynamics frame) on first use.</summary>
    private static DcaBotConfig WithLevelTakeProfit(DcaBotConfig c, Func<LevelTakeProfitSettings, LevelTakeProfitSettings> change)
    {
        var dynamics = c.Dynamics ?? new DynamicsSettings();
        return c with { Dynamics = dynamics with { LevelTakeProfit = change(dynamics.LevelTakeProfit ?? new LevelTakeProfitSettings()) } };
    }

    /// <summary>DCA-22: a level family of the stop ticked or unticked (kept in the panel's order).</summary>
    public void SetStopLevelFamily(Features.LevelFamily family, bool on)
        => Commit(WithLevelStopLoss(Config, l => l with
        {
            Families = Features.LevelModel.All.Where(f => f == family ? on : l.Families.Contains(f)).ToList()
        }));

    /// <summary>DCA-22: what happens without a level behind the ladder.</summary>
    public void SetStopLevelFallback(LevelFallback fallback) => Commit(WithLevelStopLoss(Config, l => l with { Fallback = fallback }));

    /// <summary>DCA-23: fixed ladder or ladder to the level.</summary>
    public void SetStopLevelLadder(LevelLadder ladder) => Commit(WithLevelStopLoss(Config, l => l with { Ladder = ladder }));

    /// <summary>The level stop loss block changed - created with its defaults (and the dynamics frame) on first use.</summary>
    private static DcaBotConfig WithLevelStopLoss(DcaBotConfig c, Func<LevelStopLossSettings, LevelStopLossSettings> change)
    {
        var dynamics = c.Dynamics ?? new DynamicsSettings();
        return c with { Dynamics = dynamics with { LevelStopLoss = change(dynamics.LevelStopLoss ?? new LevelStopLossSettings()) } };
    }

    /// <summary>DCA-24: a level family of the retest ticked or unticked (kept in the panel's order).</summary>
    public void SetRetestFamily(Features.LevelFamily family, bool on)
        => Commit(WithLevelRetest(Config, r => r with
        {
            Families = Features.LevelModel.All.Where(f => f == family ? on : r.Families.Contains(f)).ToList()
        }));

    /// <summary>The level retest block changed - created with its defaults (and the dynamics frame) on first use.</summary>
    private static DcaBotConfig WithLevelRetest(DcaBotConfig c, Func<LevelRetestSettings, LevelRetestSettings> change)
    {
        var dynamics = c.Dynamics ?? new DynamicsSettings();
        return c with { Dynamics = dynamics with { LevelRetest = change(dynamics.LevelRetest ?? new LevelRetestSettings()) } };
    }

    /// <summary>DCA-17: the impulse condition, readable; null with the momentum rule (or when it can't be read).</summary>
    public Gates.IndicatorGateSpec? ImpulseConditionSpec
        => Config.Dynamics?.ImpulseTrailing?.Condition is { } condition ? Gates.IndicatorGates.TryParse(condition, out _) : null;

    /// <summary>DCA-17: the impulse as an indicator condition, or null for the momentum rule.</summary>
    public void SetImpulseCondition(Gates.IndicatorGateSpec? condition)
        => Commit(WithImpulseTrailing(Config, i => i with { Condition = condition?.ToDefinition() }));

    /// <summary>The impulse trailing block changed - created with its defaults (and the dynamics frame) on first use.</summary>
    private static DcaBotConfig WithImpulseTrailing(DcaBotConfig c, Func<ImpulseTrailingSettings, ImpulseTrailingSettings> change)
    {
        var dynamics = c.Dynamics ?? new DynamicsSettings();
        return c with { Dynamics = dynamics with { ImpulseTrailing = change(dynamics.ImpulseTrailing ?? new ImpulseTrailingSettings()) } };
    }

    /// <summary>DCA-18: the reversal condition, readable; null with the percentage (or when it can't be read).</summary>
    public Gates.IndicatorGateSpec? ReversalConditionSpec
        => Config.Dynamics?.Reentry?.ReversalCondition is { } condition ? Gates.IndicatorGates.TryParse(condition, out _) : null;

    /// <summary>DCA-18: the reversal as an indicator condition, or null for the percentage.</summary>
    public void SetReversalCondition(Gates.IndicatorGateSpec? condition)
        => Commit(WithReentry(Config, r => r with { ReversalCondition = condition?.ToDefinition() }));

    /// <summary>The reentry block changed - created with its defaults (and the dynamics frame) on first use.</summary>
    private static DcaBotConfig WithReentry(DcaBotConfig c, Func<ReentrySettings, ReentrySettings> change)
    {
        var dynamics = c.Dynamics ?? new DynamicsSettings();
        return c with { Dynamics = dynamics with { Reentry = change(dynamics.Reentry ?? new ReentrySettings()) } };
    }

    /// <summary>Regular ↔ trailing take profit. Trailing gets the catalog defaults for activation/deviation if it
    /// has none; back to regular they are removed (they would otherwise change the config hash without effect).</summary>
    public void SetTakeProfitMode(TakeProfitMode mode)
    {
        var tp = Config.TakeProfit;
        var updated = mode == TakeProfitMode.Trailing
            ? tp with
            {
                Mode = mode,
                TrailingActivationPct = tp.TrailingActivationPct ?? CatalogDefault("takeProfit.trailingActivationPct"),
                TrailingDeviationPct = tp.TrailingDeviationPct ?? CatalogDefault("takeProfit.trailingDeviationPct")
            }
            : tp with { Mode = mode, TrailingActivationPct = null, TrailingDeviationPct = null };
        Commit(Config with { TakeProfit = updated });
    }

    /// <summary>Any other change (enum/select fields) - no clamping needed there.</summary>
    public void Update(Func<DcaBotConfig, DcaBotConfig> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Commit(change(Config));
    }

    // ------------------------------------------------------------------ entry conditions (I2)

    /// <summary>The indicator entry conditions in order; null where a stored one can't be read (V01 says why).</summary>
    public IReadOnlyList<Gates.IndicatorGateSpec?> EntryConditions
        => Config.EntryGates.Select(g => Gates.IndicatorGates.TryParse(g, out _)).ToList();

    /// <summary>Appends a condition (canonical form) - at most <see cref="Gates.IndicatorGates.MaxGates"/>; false if full.</summary>
    public bool AddEntryCondition(Gates.IndicatorGateSpec condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        if (Config.EntryGates.Count >= Gates.IndicatorGates.MaxGates)
        {
            return false;
        }

        Commit(Config with { EntryGates = [.. Config.EntryGates, condition.ToDefinition()] });
        return true;
    }

    public void SetEntryCondition(int index, Gates.IndicatorGateSpec condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var gates = Config.EntryGates.ToList();
        gates[index] = condition.ToDefinition();
        Commit(Config with { EntryGates = gates });
    }

    public void RemoveEntryCondition(int index)
    {
        var gates = Config.EntryGates.ToList();
        gates.RemoveAt(index);
        Commit(Config with { EntryGates = gates });
    }

    // ------------------------------------------------------------------ averaging condition (I3)

    /// <summary>The averaging condition's indicator condition; null without one or when it can't be read (V01).</summary>
    public Gates.IndicatorGateSpec? AveragingConditionSpec
        => Config.Averaging.Condition is { } condition ? Gates.IndicatorGates.TryParse(condition.Gate, out _) : null;

    /// <summary>Sets (canonical form) or removes (null) the averaging condition.</summary>
    public void SetAveragingCondition(Gates.IndicatorGateSpec? condition, AveragingConditionMode mode)
        => Commit(Config with
        {
            Averaging = Config.Averaging with
            {
                Condition = condition == null ? null : new AveragingCondition { Mode = mode, Gate = condition.ToDefinition() }
            }
        });

    // ------------------------------------------------------------------ presets & fixes

    /// <summary>"Schnelle Einrichtung": takes ONLY what the preset defines - base/averaging split of the current
    /// initial margin, the whole averaging block, TP % - and keeps everything else (direction, leverage, margin
    /// mode, SL, risk). Can be undone once via <see cref="UndoPreset"/> until the next other change.</summary>
    public void ApplyPreset(string presetKey)
    {
        var c = Config;
        var preset = DcaPresetFactory.Create(presetKey, c.InitialMargin, c.Leverage, c.MarginMode, c.Direction, c.Symbol, c.Exchange);
        var before = c;

        Commit(c with
        {
            BaseOrder = c.BaseOrder with { Margin = preset.BaseOrder.Margin },
            Averaging = preset.Averaging with { Condition = c.Averaging.Condition },
            TakeProfit = c.TakeProfit with { Pct = preset.TakeProfit.Pct }
        });

        _beforePreset = before;
        ActivePresetKey = DcaPresetFactory.Get(presetKey).Key;
    }

    /// <summary>Restores the config from right before the last preset; false if there is nothing to undo.</summary>
    public bool UndoPreset()
    {
        if (_beforePreset is not { } before)
        {
            return false;
        }

        Commit(before);
        return true;
    }

    /// <summary>Applies a one-click fix of the current <see cref="Evaluation"/>.</summary>
    public void ApplyFix(ConfigFix fix)
    {
        ArgumentNullException.ThrowIfNull(fix);
        Commit(fix.Apply(Config));
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The value the panel would store for <paramref name="path"/>: catalog bounds, then its step.</summary>
    public static decimal Clamp(string path, decimal value)
    {
        var descriptor = DcaParameterCatalog.Get(path);
        if (!descriptor.IsNumeric)
        {
            throw new ArgumentException($"'{path}' is not a numeric field.", nameof(path));
        }

        if (descriptor.Min is { } min && value < min)
        {
            value = min;
        }

        if (descriptor.Max is { } max && value > max)
        {
            value = max;
        }

        return descriptor.Kind == ParameterKind.Integer
            ? Math.Round(value, 0, MidpointRounding.AwayFromZero)
            : descriptor.Step is { } step ? RoundToStep(value, step) : value;
    }

    private static DcaBotConfig WithNumber(DcaBotConfig c, string path, decimal v)
    {
        var risk = c.Risk;
        return path switch
        {
            "leverage" => c with { Leverage = v },
            "baseOrder.margin" => c with { BaseOrder = c.BaseOrder with { Margin = v } },
            "baseOrder.limitTimeoutSec" => c with { BaseOrder = c.BaseOrder with { LimitTimeoutSec = (int)v } },
            "baseOrder.maxReprices" => c with { BaseOrder = c.BaseOrder with { MaxReprices = (int)v } },
            "averaging.margin" => c with { Averaging = c.Averaging with { Margin = v } },
            "averaging.count" => WithAveragingCount(c, (int)v),
            "averaging.stepPct" => c with { Averaging = c.Averaging with { StepPct = v } },
            "averaging.stepMultiplier" => c with { Averaging = c.Averaging with { StepMultiplier = v } },
            "averaging.amountMultiplier" => c with { Averaging = c.Averaging with { AmountMultiplier = v } },
            "averaging.maxActive" => c with { Averaging = c.Averaging with { MaxActive = Math.Min((int)v, Math.Max(1, c.Averaging.Count)) } },
            "takeProfit.pct" => c with { TakeProfit = c.TakeProfit with { Pct = v } },
            "takeProfit.trailingActivationPct" => c with { TakeProfit = c.TakeProfit with { TrailingActivationPct = v } },
            "takeProfit.trailingDeviationPct" => c with { TakeProfit = c.TakeProfit with { TrailingDeviationPct = v } },
            "stopLoss.pct" => c with { StopLoss = c.StopLoss with { Pct = v } },
            "risk.pumpDump.windowMinutes" => c with { Risk = risk with { PumpDump = risk.PumpDump with { WindowMinutes = (int)v } } },
            "risk.pumpDump.thresholdPct" => c with { Risk = risk with { PumpDump = risk.PumpDump with { ThresholdPct = v } } },
            "risk.pumpDump.cooldownMinutes" => c with { Risk = risk with { PumpDump = risk.PumpDump with { CooldownMinutes = (int)v } } },
            "risk.totalProfitTarget.value" => c with { Risk = risk with { TotalProfitTarget = (risk.TotalProfitTarget ?? new ThresholdSetting()) with { Value = v } } },
            "risk.maxTotalLoss.value" => c with { Risk = risk with { MaxTotalLoss = (risk.MaxTotalLoss ?? new ThresholdSetting()) with { Value = v } } },
            "risk.maxPrice" => c with { Risk = risk with { MaxPrice = v } },
            "risk.minPrice" => c with { Risk = risk with { MinPrice = v } },
            "cycleCooldownSeconds" => c with { CycleCooldownSeconds = (int)v },
            "dynamics.impulseTrailing.windowMinutes" => WithImpulseTrailing(c, i => i with { WindowMinutes = (int)v }),
            "dynamics.impulseTrailing.risePct" => WithImpulseTrailing(c, i => i with { RisePct = v }),
            "dynamics.impulseTrailing.fadePct" => WithImpulseTrailing(c, i => i with { FadePct = v }),
            "dynamics.impulseTrailing.approachPct" => WithImpulseTrailing(c, i => i with { ApproachPct = v }),
            "dynamics.impulseTrailing.deviationPct" => WithImpulseTrailing(c, i => i with { DeviationPct = v }),
            "dynamics.impulseTrailing.floorBufferPct" => WithImpulseTrailing(c, i => i with { FloorBufferPct = v }),
            "dynamics.impulseTrailing.maxRideMinutes" => WithImpulseTrailing(c, i => i with { MaxRideMinutes = (int)v }),
            "dynamics.reentry.pullbackPct" => WithReentry(c, r => r with { PullbackPct = v }),
            "dynamics.reentry.reversalPct" => WithReentry(c, r => r with { ReversalPct = v }),
            "dynamics.reentry.maxWaitMinutes" => WithReentry(c, r => r with { MaxWaitMinutes = (int)v }),
            "dynamics.levelTakeProfit.swingPct" => WithLevelTakeProfit(c, l => l with { SwingPct = (int)v }),
            "dynamics.levelTakeProfit.clusterPct" => WithLevelTakeProfit(c, l => l with { ClusterPct = v }),
            "dynamics.levelTakeProfit.minPct" => WithLevelTakeProfit(c, l => l with { MinPct = v }),
            "dynamics.levelTakeProfit.maxPct" => WithLevelTakeProfit(c, l => l with { MaxPct = v }),
            "dynamics.levelTakeProfit.bufferPct" => WithLevelTakeProfit(c, l => l with { BufferPct = v }),
            "dynamics.levelTakeProfit.rrMin" => WithLevelTakeProfit(c, l => l with { RrMin = v }),
            "dynamics.levelTakeProfit.minMovePct" => WithLevelTakeProfit(c, l => l with { MinMovePct = v }),
            "dynamics.levelTakeProfit.maxStepPct" => WithLevelTakeProfit(c, l => l with { MaxStepPct = v }),
            "dynamics.levelTakeProfit.freezePct" => WithLevelTakeProfit(c, l => l with { FreezePct = v }),
            "dynamics.levelStopLoss.swingPct" => WithLevelStopLoss(c, l => l with { SwingPct = (int)v }),
            "dynamics.levelStopLoss.clusterPct" => WithLevelStopLoss(c, l => l with { ClusterPct = v }),
            "dynamics.levelStopLoss.bufferPct" => WithLevelStopLoss(c, l => l with { BufferPct = v }),
            "dynamics.levelStopLoss.maxPct" => WithLevelStopLoss(c, l => l with { MaxPct = v }),
            "dynamics.levelStopLoss.ladderMinPct" => WithLevelStopLoss(c, l => l with { LadderMinPct = v }),
            "dynamics.levelStopLoss.breakEven.triggerRr" => WithLevelStopLoss(c, l => l with { BreakEven = l.BreakEven with { TriggerRr = v } }),
            "dynamics.levelStopLoss.breakEven.bufferPct" => WithLevelStopLoss(c, l => l with { BreakEven = l.BreakEven with { BufferPct = v } }),
            "dynamics.levelStopLoss.breakEven.minGapPct" => WithLevelStopLoss(c, l => l with { BreakEven = l.BreakEven with { MinGapPct = v } }),
            "dynamics.levelRetest.swingPct" => WithLevelRetest(c, r => r with { SwingPct = (int)v }),
            "dynamics.levelRetest.validCandles" => WithLevelRetest(c, r => r with { ValidCandles = (int)v }),
            "dynamics.levelRetest.tolerancePct" => WithLevelRetest(c, r => r with { TolerancePct = v }),
            "dynamics.levelRetest.impulsePct" => WithLevelRetest(c, r => r with { ImpulsePct = v }),
            "dynamics.levelRetest.impulseWindowMinutes" => WithLevelRetest(c, r => r with { ImpulseWindowMinutes = (int)v }),
            _ => throw new ArgumentException($"'{path}' is not an editable numeric field.", nameof(path))
        };
    }

    private static DcaBotConfig WithAveragingCount(DcaBotConfig c, int count)
    {
        var averaging = c.Averaging;
        var maxActive = averaging.MaxActive >= averaging.Count ? count : Math.Min(averaging.MaxActive, count);
        return c with { Averaging = averaging with { Count = count, MaxActive = Math.Max(1, maxActive) } };
    }

    private static ThresholdSetting DefaultThreshold(string valuePath) => new() { Value = CatalogDefault(valuePath) };

    private static decimal CatalogDefault(string path) => (decimal)DcaParameterCatalog.Get(path).DefaultValue!;

    private decimal? DefaultRangePrice(decimal percentOfPrice)
        => Market is { } market
            ? RoundToStep(market.ReferencePrice * percentOfPrice / 100, market.Rules.TickSize)
            : null;

    private static decimal RoundToStep(decimal value, decimal step)
        => step > 0 ? Math.Round(value / step, 0, MidpointRounding.AwayFromZero) * step : value;

    private void Commit(DcaBotConfig config, bool keepPreset = false)
    {
        Config = config;
        if (!keepPreset)
        {
            _beforePreset = null;
            ActivePresetKey = null;
        }

        Revision++;
        Evaluate();
    }

    private void Evaluate()
        => Evaluation = Market is { } market
            ? DcaConfigValidator.Evaluate(Config, market.ReferencePrice, market.Rules, ValidationContext)
            : null;
}
