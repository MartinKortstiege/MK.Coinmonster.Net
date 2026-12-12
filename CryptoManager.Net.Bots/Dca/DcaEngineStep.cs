using System.Collections.Immutable;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Gates;

namespace CryptoManager.Net.Bots.Dca;

/// <summary>
/// Handles ONE event for <see cref="DcaEngine"/>: holds the evolving immutable state and the emitted commands. Every
/// rule of ARCHITEKTUR §6.3 lives here; the numbers in the comments refer to those rules.
/// </summary>
internal sealed class DcaEngineStep
{
    /// <summary>Rule 11: retries after the first rejection of the base order before the bot goes to Error.</summary>
    private const int MaxBaseRetries = 3;

    private const int MaxTakeProfitRetries = 5;
    private const int MaxCloseRetries = 5;

    private readonly DateTime _now;

    public DcaEngineStep(DcaBotState state, DateTime now)
    {
        _now = now;
        State = state with { Now = now };
    }

    public DcaBotState State { get; private set; }

    public List<BotCommand> Commands { get; } = [];

    private DcaBotConfig Config => State.Config;

    private SymbolTradingRules Rules => State.Rules;

    private TradeDirection Direction => Config.Direction;

    private int Dir => Config.Direction.Sign();

    private OrderSide EntrySide => Direction == TradeDirection.Long ? OrderSide.Buy : OrderSide.Sell;

    private OrderSide ExitSide => Direction == TradeDirection.Long ? OrderSide.Sell : OrderSide.Buy;

    private DcaCycleState? Cycle => State.Cycle;

    /// <summary>DCA-21: the take profit at a level; null when off.</summary>
    private LevelTakeProfitSettings? LevelTp => Config.Dynamics?.LevelTakeProfit;

    /// <summary>DCA-22: the stop loss at a level with break-even; null when off.</summary>
    private LevelStopLossSettings? LevelSl => Config.Dynamics?.LevelStopLoss;

    /// <summary>DCA-24: the start after a level retest; null when off.</summary>
    private LevelRetestSettings? Retest => Config.Dynamics?.LevelRetest;

    public void Handle(BotEvent evt)
    {
        switch (evt)
        {
            case BotStarted e:
                OnBotStarted(e);
                break;
            case CandleClosed e:
                OnCandleClosed(e);
                break;
            case PriceObserved e:
                OnPriceObserved(e.Price);
                break;
            case OrderAccepted e:
                OnOrderAccepted(e);
                break;
            case OrderFilled e:
                OnOrderFilled(e);
                break;
            case OrderCanceled e:
                OnOrderCanceled(e);
                break;
            case OrderRejected e:
                OnOrderRejected(e);
                break;
            case PositionChangedExternally e:
                OnPositionChangedExternally(e);
                break;
            case FundingApplied e:
                OnFundingApplied(e);
                break;
            case TimerElapsed:
                break; // due timers are processed below, after every event
            case PauseRequested:
                OnPause();
                break;
            case ResumeRequested:
                OnResume();
                break;
            case StopRequested e:
                OnStop(e.Mode);
                break;
            case ConfigChangeRequested e:
                OnConfigChange(e.NewConfig);
                break;
            default:
                throw new NotSupportedException($"Unknown bot event {evt.GetType().Name}.");
        }

        ProcessDueTimers();
    }

    // ===================================================================================== lifecycle events

    private void OnBotStarted(BotStarted e)
    {
        if (State.Status != BotStatus.Draft)
        {
            Journal(JournalLevel.Warning, BotJournalEventType.UnexpectedEvent, "Start ignoriert – der Bot läuft bereits oder ist beendet.",
                ("status", State.Status));
            return;
        }

        State = State with { LastPrice = e.ReferencePrice };
        Emit(new EnsureMarketSetup(Config.Leverage, Config.MarginMode, OneWay: true));
        SetStatus(BotStatus.Running, null, "Bot gestartet", BotJournalEventType.BotStarted);
        TryStartCycle();
    }

    private void OnPause()
    {
        if (State.Status != BotStatus.Running)
        {
            return;
        }

        SetStatus(BotStatus.Paused, null, "Bot pausiert – es werden keine neuen Zyklen gestartet", BotJournalEventType.BotPaused);
    }

    private void OnResume()
    {
        if (State.Status != BotStatus.Paused)
        {
            return;
        }

        SetStatus(BotStatus.Running, null, "Bot fortgesetzt", BotJournalEventType.BotResumed);
        TryStartCycle();
    }

    /// <summary>Rule 9.</summary>
    private void OnStop(StopMode mode)
    {
        if (State.Status is BotStatus.Stopped)
        {
            return;
        }

        if (mode == StopMode.KeepPosition)
        {
            if (Cycle is { } cycle)
            {
                foreach (var order in cycle.Orders.Where(o => o.IsWorking))
                {
                    RequestCancel(order.Ref);
                }

                if (cycle.PositionTakeProfitStop != null)
                {
                    ClearPositionStop(PositionStopKind.TakeProfit);
                }

                if (cycle.PositionQuantity > 0 && cycle.StopLossPrice != null)
                {
                    Journal(JournalLevel.Info, BotJournalEventType.BotStopping,
                        "Die Position bleibt offen – der Stop Loss an der Börse bleibt bestehen.", ("stopLoss", cycle.StopLossPrice));
                }

                FinishCycle(CloseReason.BotStop, positionLeftOpen: Cycle!.PositionQuantity > 0);
            }

            SetStatus(BotStatus.Stopped, BotStopReason.BotStop, "Bot gestoppt – die Position bleibt bestehen", BotJournalEventType.BotStopped);
            return;
        }

        EndCycleAndStop(CloseReason.BotStop, BotStopReason.BotStop, "Bot wird gestoppt – die Position wird geschlossen");
    }

    /// <summary>Rule 10 - by field class (decision E6).</summary>
    private void OnConfigChange(DcaBotConfig newConfig)
    {
        newConfig = DcaDynamics.Effective(newConfig);
        var changes = DcaConfigSchema.ClassifyChanges(Config, newConfig);
        if (changes.Count == 0)
        {
            return;
        }

        var identityChanges = changes.Where(c => c.FieldClass == FieldClass.Identity).Select(c => c.Path).ToList();
        if (identityChanges.Count > 0)
        {
            Journal(JournalLevel.Error, BotJournalEventType.ConfigChangeRejected,
                "Konfigurationsänderung abgelehnt: Börse, Währungspaar und Richtung eines Bots sind nicht änderbar.",
                ("fields", string.Join(",", identityChanges)));
            return;
        }

        var ladderChanged = changes.Any(c => c.FieldClass == FieldClass.Ladder);
        var trailingModeChanged = newConfig.TakeProfit.Mode != Config.TakeProfit.Mode;
        var riskApplied = Config with { TakeProfit = newConfig.TakeProfit, StopLoss = newConfig.StopLoss, Risk = newConfig.Risk };
        var pending = ladderChanged
            ? newConfig
            : State.PendingConfig is { } existing
                ? existing with { TakeProfit = newConfig.TakeProfit, StopLoss = newConfig.StopLoss, Risk = newConfig.Risk }
                : null;

        State = State with { Config = riskApplied, PendingConfig = pending };
        Journal(JournalLevel.Info, BotJournalEventType.ConfigChanged,
            ladderChanged
                ? "Konfiguration geändert – Risiko-Einstellungen gelten sofort, die Order-Leiter ab dem nächsten Zyklus."
                : "Konfiguration geändert – gilt sofort.",
            ("fields", string.Join(",", changes.Select(c => $"{c.Path}:{c.FieldClass}"))));

        if (Cycle is { Phase: CyclePhase.InPosition })
        {
            if (trailingModeChanged)
            {
                UpdateCycle(c => c with { TrailingTakeProfitArmed = false, TrailingTakeProfitExtreme = null });
            }

            RefreshTakeProfit();
            RefreshStopLossForConfigChange();
            MaintainAveragingOrders();
        }

        if (!CheckTargets())
        {
            TryStartCycle();
        }
    }

    // ===================================================================================== market events

    private void OnCandleClosed(CandleClosed e)
    {
        var previousClose = State.RecentCloses.Count > 0 ? State.RecentCloses[^1].Close : (decimal?)null;
        var closes = State.RecentCloses.Add(new CloseSample(e.Time, e.Candle.Close));
        var keepMinutes = Math.Max(1, RequiredHistoryMinutes());
        var cutoff = e.Time.AddMinutes(-keepMinutes);
        while (closes.Count > 1 && closes[0].CloseTime < cutoff)
        {
            closes = closes.RemoveAt(0);
        }

        State = State with { LastPrice = e.Candle.Close, RecentCloses = closes, LastMarketContext = e.MarketContext };
        UpdateLevelRetest(e, previousClose);
        EvaluateGates();
        ApplyAveragingCondition(e.Candle);
        UpdateLevelStopLoss(e.Candle.Close);
        if (UpdateLevelTakeProfit(start: false))
        {
            RefreshTakeProfit();
        }

        ApplyImpulse(e.Candle.Close);

        if (Cycle is { Phase: CyclePhase.BaseOrderPending, BaseRetryPending: true } && State.Status is BotStatus.Running or BotStatus.Paused)
        {
            RetryBaseOrder();
        }

        UpdateReentry(e.Candle.Close, candleClose: true);
        TryStartCycle();
    }

    private void OnPriceObserved(decimal price)
    {
        State = State with { LastPrice = price };

        if (Cycle is { Phase: CyclePhase.InPosition, TakeProfitRetryPending: true })
        {
            RefreshTakeProfit(force: true);
        }

        if (Cycle is { Phase: CyclePhase.Closing, CloseRetryPending: true } closing)
        {
            IssueClose(closing.PendingCloseReason ?? CloseReason.External, closing.StopAfterClose);
        }

        if (Cycle is { Phase: CyclePhase.InPosition })
        {
            UpdateTrailingStopLoss(price);
        }

        if (Cycle is { Phase: CyclePhase.InPosition })
        {
            UpdateTrailingTakeProfit(price);
        }

        if (Cycle is { Phase: CyclePhase.InPosition })
        {
            UpdateImpulseRide(price);
        }

        if (CheckTargets())
        {
            return;
        }

        UpdateReentry(price, candleClose: false);
        TryStartCycle();
    }

    private void OnFundingApplied(FundingApplied e)
    {
        if (Cycle != null)
        {
            UpdateCycle(c => c with { Funding = c.Funding + e.Amount });
            return;
        }

        State = State with
        {
            Totals = State.Totals with { Funding = State.Totals.Funding + e.Amount, RealizedPnl = State.Totals.RealizedPnl + e.Amount }
        };
    }

    // ===================================================================================== order events

    private void OnOrderAccepted(OrderAccepted e)
    {
        if (FindOrder(e.Ref) is not { } order)
        {
            UnexpectedOrderEvent(e.Ref, "Bestätigung");
            return;
        }

        SetOrder(order with
        {
            Status = order.Status == BotOrderStatus.PendingNew ? BotOrderStatus.Open : order.Status,
            ExchangeOrderId = e.ExchangeOrderId ?? order.ExchangeOrderId
        });
    }

    private void OnOrderFilled(OrderFilled e)
    {
        if (FindOrder(e.Ref) is not { } order)
        {
            UnexpectedOrderEvent(e.Ref, "Füllung");
            return;
        }

        var delta = e.CumulativeQuantity - order.FilledQuantity;
        if (delta <= 0)
        {
            return; // duplicate or stale cumulative state - idempotent
        }

        var deltaNotional = e.CumulativeQuantity * e.AveragePrice - order.FilledQuantity * order.AverageFillPrice;
        var deltaFee = e.CumulativeFee - order.Fee;
        var completely = e.CumulativeQuantity >= order.Quantity;
        var status = completely ? BotOrderStatus.Filled
            : order.Status == BotOrderStatus.CancelRequested ? BotOrderStatus.CancelRequested
            : BotOrderStatus.PartiallyFilled;

        SetOrder(order with { FilledQuantity = e.CumulativeQuantity, AverageFillPrice = e.AveragePrice, Fee = e.CumulativeFee, Status = status });
        UpdateCycle(c => c with { Fees = c.Fees + deltaFee });

        if (order.Ref.IsEntry)
        {
            OnEntryFill(order, delta, deltaNotional, completely);
        }
        else
        {
            OnExitFill(order, delta, deltaNotional / delta, completely);
        }
    }

    private void OnOrderCanceled(OrderCanceled e)
    {
        if (FindOrder(e.Ref) is not { } order)
        {
            UnexpectedOrderEvent(e.Ref, "Stornierung");
            return;
        }

        if (order.Status != BotOrderStatus.Filled)
        {
            SetOrder(order with { Status = BotOrderStatus.Canceled });
        }

        // Rule 2: the re-priced base order is placed only once the old one is confirmed gone - never two base orders.
        if (e.Ref.Role == OrderRole.Base
            && Cycle is { Phase: CyclePhase.BaseOrderPending, BaseRepricePending: true } cycle
            && !cycle.Orders.Any(o => o.Ref.Role == OrderRole.Base && o.IsActive))
        {
            RepriceBaseOrder();
        }

        // I3: a withdrawn averaging order is gone - a part filled meanwhile keeps the level from being placed again, and
        // a condition that holds again by now gets its order back (never two orders for one level).
        if (e.Ref.Role == OrderRole.Averaging && Config.Averaging.Condition != null && Cycle is { Phase: CyclePhase.InPosition } current
            && current.Ladder.FirstOrDefault(l => l.Index == e.Ref.Index) is { Status: LadderLevelStatus.Pending } level)
        {
            if (order.FilledQuantity > 0)
            {
                SkipLevel(level, "nach dem Zurückziehen teilweise gefüllt");
            }

            MaintainAveragingOrders();
        }
    }

    /// <summary>Rule 11.</summary>
    private void OnOrderRejected(OrderRejected e)
    {
        if (FindOrder(e.Ref) is not { } order)
        {
            UnexpectedOrderEvent(e.Ref, "Ablehnung");
            return;
        }

        SetOrder(order with { Status = BotOrderStatus.Rejected });
        Journal(JournalLevel.Warning, BotJournalEventType.OrderRejected, $"Order {e.Ref} wurde abgelehnt: {e.Reason}",
            ("order", e.Ref), ("reason", e.Reason));

        switch (e.Ref.Role)
        {
            case OrderRole.Base:
            {
                var rejects = Cycle!.BaseRejects + 1;
                UpdateCycle(c => c with { BaseRejects = rejects, BaseTimeoutAt = null });
                if (rejects > MaxBaseRetries)
                {
                    SetError($"Die Basisorder wurde {rejects}-mal abgelehnt: {e.Reason}");
                }
                else
                {
                    UpdateCycle(c => c with { BaseRetryPending = true });
                }

                break;
            }
            case OrderRole.Averaging:
                SetLevelStatus(e.Ref.Index, LadderLevelStatus.Skipped);
                Journal(JournalLevel.Warning, BotJournalEventType.AveragingOrderSkipped,
                    $"MO {e.Ref.Index} wird übersprungen (abgelehnt).", ("level", e.Ref.Index));
                MaintainAveragingOrders();
                break;
            case OrderRole.TakeProfit:
            {
                var retries = Cycle!.TakeProfitRetries + 1;
                UpdateCycle(c => c with { TakeProfitRetries = retries, TakeProfitRetryPending = retries <= MaxTakeProfitRetries });
                if (retries > MaxTakeProfitRetries)
                {
                    Journal(JournalLevel.Error, BotJournalEventType.OrderRejected,
                        "Take Profit kann nicht platziert werden – keine weiteren Versuche, der Stop Loss schützt weiter.");
                }

                break;
            }
            case OrderRole.Close:
            {
                var retries = Cycle!.CloseRetries + 1;
                UpdateCycle(c => c with { CloseRetries = retries, CloseRetryPending = retries <= MaxCloseRetries });
                if (retries > MaxCloseRetries)
                {
                    SetError("Die Position konnte nicht geschlossen werden.");
                }

                break;
            }
        }
    }

    /// <summary>Rules 6 and 8 (native SL / market TP / liquidation), plus manual interventions.</summary>
    private void OnPositionChangedExternally(PositionChangedExternally e)
    {
        if (Cycle is not { } cycle)
        {
            Journal(JournalLevel.Warning, BotJournalEventType.UnexpectedEvent, "Positionsänderung ohne laufenden Zyklus ignoriert.",
                ("quantity", e.Quantity), ("reason", e.Reason));
            return;
        }

        if (e.Quantity > cycle.PositionQuantity)
        {
            var average = e.AveragePrice ?? cycle.AveragePrice;
            UpdateCycle(c => c with
            {
                PositionQuantity = e.Quantity,
                PositionNotional = average * e.Quantity,
                MaxPositionQuantity = Math.Max(c.MaxPositionQuantity, e.Quantity)
            });
            Journal(JournalLevel.Warning, BotJournalEventType.PositionChangedExternally, "Die Position wurde außerhalb des Bots vergrößert.",
                ("quantity", e.Quantity), ("reason", e.Reason));
            RefreshTakeProfit();
            return;
        }

        var closedQuantity = cycle.PositionQuantity - e.Quantity;
        var exitPrice = e.ExitPrice ?? State.LastPrice ?? cycle.AveragePrice;
        var realized = Dir * closedQuantity * (exitPrice - cycle.AveragePrice);
        var averageBefore = cycle.AveragePrice;
        UpdateCycle(c => c with
        {
            RealizedGross = c.RealizedGross + realized,
            Fees = c.Fees + (e.Fee ?? 0),
            PositionQuantity = e.Quantity,
            PositionNotional = averageBefore * e.Quantity
        });

        var level = e.Reason switch
        {
            ExternalChangeReason.Liquidation => JournalLevel.Error,
            ExternalChangeReason.Manual or ExternalChangeReason.Unknown => JournalLevel.Warning,
            _ => JournalLevel.Info
        };
        // DCA-17: during an impulse ride the stop at the exchange is the floor - a profit exit, not a stop loss.
        var floorHit = e.Reason == ExternalChangeReason.StopLoss && cycle.TakeProfitPhase == TakeProfitPhase.Riding;
        Journal(level, floorHit ? BotJournalEventType.ImpulseRideEnded : BotJournalEventType.PositionChangedExternally,
            floorHit ? $"Impuls-Ritt beendet ({ExitText(ImpulseExit.Floor)}) bei {F(exitPrice)}." : PositionChangeMessage(e.Reason),
            ("quantity", e.Quantity), ("exitPrice", exitPrice), ("reason", e.Reason), ("realized", realized));

        if (e.Quantity > 0)
        {
            RefreshTakeProfit();
            return;
        }

        if (floorHit)
        {
            UpdateCycle(c => c with { RideExit = c.RideExit ?? ImpulseExit.Floor });
        }

        var reason = e.Reason switch
        {
            ExternalChangeReason.StopLoss when floorHit => CloseReason.ImpulseTrailing,
            ExternalChangeReason.StopLoss => Config.StopLoss.Mode == StopLossMode.Trailing ? CloseReason.TrailingStopLoss : CloseReason.StopLoss,
            ExternalChangeReason.TakeProfit => CloseReason.TakeProfit,
            ExternalChangeReason.Liquidation => CloseReason.Liquidation,
            _ => CloseReason.External
        };
        CloseCycle(reason, exitPrice);
    }

    // ===================================================================================== rule 1: cycle start

    private void TryStartCycle()
    {
        if (State.Status != BotStatus.Running || Cycle != null || State.LastPrice is not { } price)
        {
            return;
        }

        if (State.NextCycleAllowedAt is { } next && _now < next)
        {
            return;
        }

        if (WaitsForReentry())
        {
            return;
        }

        if (!EvaluateGates())
        {
            return;
        }

        ApplyPendingConfig();

        var scale = Config.Risk.ReinvestProfit && Config.InitialMargin > 0
            ? (Config.InitialMargin + Math.Max(0, State.Totals.RealizedPnl)) / Config.InitialMargin
            : 1m;
        var quantity = DcaPriceRules.OrderQuantity(Config.BaseOrder.Margin * scale, Config.Leverage, price, Rules.QtyStep);
        if (quantity <= 0 || quantity < Rules.MinQty || quantity * price < Rules.MinNotional)
        {
            SetError($"Die Basisorder ({F(quantity)}) unterschreitet die Mindestordergröße der Börse.");
            return;
        }

        var number = State.LastCycleNumber + 1;
        State = State with
        {
            LastCycleNumber = number,
            Cycle = new DcaCycleState
            {
                Number = number,
                Phase = CyclePhase.BaseOrderPending,
                StartedAt = _now,
                MarginScale = scale,
                BaseTargetQuantity = quantity,
                RetestLevel = State.LevelRetest?.Signal?.Family
            }
        };
        if (State.LevelRetest is { Signal: not null } retest)
        {
            State = State with { LevelRetest = retest with { Signal = null } };
        }

        Journal(JournalLevel.Info, BotJournalEventType.CycleStarted, $"Zyklus {number} gestartet.",
            ("cycle", number), ("price", price), ("quantity", quantity), ("marginScale", scale));

        PlaceBaseOrder(quantity, Config.BaseOrder.OrderType == DcaOrderType.Limit ? OrderKind.Limit : OrderKind.Market);
    }

    private void ApplyPendingConfig()
    {
        if (State.PendingConfig is not { } pending)
        {
            return;
        }

        var previous = Config;
        State = State with { Config = pending, PendingConfig = null };
        Journal(JournalLevel.Info, BotJournalEventType.ConfigApplied, "Geänderte Order-Leiter gilt ab diesem Zyklus.");
        if (previous.Leverage != pending.Leverage || previous.MarginMode != pending.MarginMode)
        {
            Emit(new EnsureMarketSetup(pending.Leverage, pending.MarginMode, OneWay: true));
        }
    }

    /// <summary>
    /// Evaluates all gates. Cooldowns (BlockedUntil) are always recorded; the open/blocked decision is journaled -
    /// once per change - only while the bot waits for a start, so price moves during a cycle don't flood the journal.
    /// </summary>
    private bool EvaluateGates()
    {
        IReadOnlyList<IEntryGate> gates;
        try
        {
            gates = GateFactory.Create(Config);
        }
        catch (NotSupportedException ex)
        {
            SetError(ex.Message);
            return false;
        }

        var context = new GateContext(_now, State.LastPrice, State.RecentCloses, State.LastMarketContext);
        var decisions = gates.Select(g => g.Evaluate(context)).ToList();
        var waitsForStart = Cycle == null && State.Status == BotStatus.Running && State.Reentry == null;

        // DCA-24: a start only at the close that confirmed a retest (or until the next close).
        if (Retest != null && waitsForStart)
        {
            decisions.Add(State.LevelRetest?.Signal is { } signal
                ? GateDecision.Open(RetestGateName, $"{RetestGateName}: Retest am {signal.Text} bestätigt")
                : GateDecision.Blocked(RetestGateName, $"{RetestGateName}: Durchbruch und Retest an einem Level stehen aus"));
        }

        // DCA-21/22: only when everything else lets the bot start - the checks plan the ladder.
        if ((LevelTp is { Fallback: LevelFallback.NoStart } || LevelSl is { Fallback: LevelFallback.NoStart }) && waitsForStart
            && decisions.All(d => d.Status == GateStatus.Open) && !(State.Gates.BlockedUntil is { } cooldown && _now < cooldown))
        {
            decisions.AddRange(StartLevelDecisions());
        }

        var gateState = State.Gates;
        foreach (var decision in decisions)
        {
            if (decision.BlockedUntil is { } until && (gateState.BlockedUntil == null || until > gateState.BlockedUntil))
            {
                gateState = gateState with { BlockedUntil = until, BlockedUntilGate = decision.GateName };
            }
        }

        var blocking = decisions.Where(d => d.Status == GateStatus.Blocked).Select(d => d.GateName).ToList();
        if (gateState.BlockedUntil is { } blockedUntil && _now < blockedUntil && gateState.BlockedUntilGate is { } cooldownGate && !blocking.Contains(cooldownGate))
        {
            blocking.Add(cooldownGate);
        }

        var blockingText = blocking.Count == 0 ? null : string.Join(DcaEngine.GateSeparator, blocking.Distinct().Order(StringComparer.Ordinal));
        // DCA-18: while the reentry waits, "Alle Startbedingungen erfüllt" would be misleading - the gates count after it.
        var waitingForStart = State.Status == BotStatus.Running && Cycle == null && State.Reentry == null;
        if (waitingForStart && blockingText != gateState.BlockingGates)
        {
            if (blockingText == null)
            {
                Journal(JournalLevel.Info, BotJournalEventType.GateOpened, "Alle Startbedingungen erfüllt.");
            }
            else
            {
                var reasons = decisions.Where(d => d.Status == GateStatus.Blocked).Select(d => d.Reason).ToList();
                if (reasons.Count == 0)
                {
                    reasons.Add($"Sperrzeit nach {gateState.BlockedUntilGate} bis {gateState.BlockedUntil:u}");
                }

                Journal(JournalLevel.Info, BotJournalEventType.GateBlocked, "Zyklusstart gesperrt: " + string.Join("; ", reasons),
                    ("gates", blockingText), ("blockedUntil", gateState.BlockedUntil));
            }

            gateState = gateState with { BlockingGates = blockingText };
        }

        State = State with { Gates = gateState };
        return blockingText == null;
    }

    /// <summary>The gate name of the level TP's start check (DCA-21) - as "Start gesperrt durch" shows it.</summary>
    internal const string RrGateName = "RR zu klein";

    /// <summary>The gate name of the level SL's start check (DCA-22).</summary>
    internal const string StopLevelGateName = "Kein SL-Level";

    /// <summary>The gate name of "Leiter bis zum Level" (DCA-23): levels there, but no ladder fits above one.</summary>
    internal const string LadderGateName = "Leiter passt nicht";

    /// <summary>The gate name of "Einstieg nach Level-Retest" (DCA-24).</summary>
    internal const string RetestGateName = "Kein Retest";

    /// <summary>DCA-24, §9.8 E, at every candle close (also during a cycle, so a breakout before its end counts): breakouts
    /// through the block's levels wait for their retest; a confirmed retest is the signal of this close. Journaled while
    /// the bot waits for a start.</summary>
    private void UpdateLevelRetest(CandleClosed e, decimal? previousClose)
    {
        if (Retest is not { } settings)
        {
            return;
        }

        var move = settings.ImpulsePct != null ? MomentumPct(settings.ImpulseWindowMinutes) : null;
        var (next, breakouts) = LevelRetest.Next(settings, Direction, State.LevelRetest ?? new LevelRetestState(), e.Time, e.Candle, previousClose, move,
            e.MarketContext);
        State = State with { LevelRetest = next };
        if (Cycle != null || State.Status != BotStatus.Running)
        {
            return;
        }

        var through = Dir > 0 ? "über" : "unter";
        foreach (var breakout in breakouts)
        {
            Journal(JournalLevel.Info, BotJournalEventType.LevelRetest,
                $"Durchbruch {through} {breakout.Text} bei {F(e.Candle.Close)} – wartet {settings.ValidCandles} Kerzen auf den Retest.",
                ("level", breakout.LevelName), ("price", e.Candle.Close));
        }

        if (next.Signal is { } signal)
        {
            Journal(JournalLevel.Info, BotJournalEventType.LevelRetest, $"Retest am {signal.Text} {F(signal.LevelPrice)} bestätigt – Start frei.",
                ("level", signal.LevelName), ("levelPrice", signal.LevelPrice), ("price", e.Candle.Close));
        }
    }

    /// <summary>
    /// DCA-21/22/23, §9.8 C, with the base order alone (A = P₀, the worst case) and the ladder a start at the price would get
    /// (with "Leiter bis zum Level" the one ending at the level): a level behind the ladder for the stop (else "Kein SL-Level"
    /// or "Leiter passt nicht"), and a level giving RR ≥ rrMin against that stop (else "RR zu klein"). Only the blocks with
    /// the fallback "kein Start" decide. Reasons carry no values (journaled on change).
    /// </summary>
    private IEnumerable<GateDecision> StartLevelDecisions()
    {
        var price = State.LastPrice ?? 0;
        var plan = price > 0 ? TryPlan(Config, price) : null;
        var stopLoss = Config.StopLoss.Enabled ? plan?.Orders[0].StopLossPriceAfter : null;
        if (LevelSl is { } levelSl)
        {
            var levelInReach = false;
            var level = levelSl.Ladder == LevelLadder.ToLevel
                ? LevelStopLoss.FitLadder(levelSl, Config, State.LastMarketContext, price, Rules, out levelInReach)?.Stop
                : null;
            if (level == null && (levelSl.Ladder == LevelLadder.Fixed || levelSl.Fallback == LevelFallback.Percent))
            {
                level = plan == null ? null : PlannedLevelStop(levelSl, plan);
            }

            if (level != null)
            {
                stopLoss = level.Price;
            }

            if (levelSl.Fallback == LevelFallback.NoStart)
            {
                if (level == null)
                {
                    yield return levelInReach
                        ? GateDecision.Blocked(LadderGateName, $"{LadderGateName}: die Leiter passt über kein Level (Mindestabdeckung, Liquidation)")
                        : GateDecision.Blocked(StopLevelGateName,
                            $"{StopLevelGateName}: kein Level hinter der Leiter innerhalb {F(levelSl.MaxPct)} % und vor der Liquidation");
                    yield break;
                }

                yield return GateDecision.Open(StopLevelGateName, $"{StopLevelGateName}: Level hinter der Leiter");
            }
        }

        if (LevelTp is { Fallback: LevelFallback.NoStart } levelTp)
        {
            yield return stopLoss is { } stop && LevelTakeProfit.Select(levelTp, Direction, State.LastMarketContext, price, stop, price, Rules.TickSize) != null
                ? GateDecision.Open(RrGateName, $"{RrGateName}: Level mit RR ≥ {F(levelTp.RrMin)}")
                : GateDecision.Blocked(RrGateName, $"{RrGateName}: kein Level mit RR ≥ {F(levelTp.RrMin)}");
        }
    }

    /// <summary>DCA-22: the level stop of a ladder - behind its last order, near its max. weighted average, before its
    /// liquidation.</summary>
    private LevelStop? PlannedLevelStop(LevelStopLossSettings levelSl, DcaPlan plan)
        => LevelStopLoss.Select(levelSl, Direction, State.LastMarketContext, plan.LastOrder.Price, plan.MaxWeightedAveragePrice,
            plan.LastOrder.LiquidationPrice, Rules.TickSize);

    private DcaPlan? TryPlan(DcaBotConfig config, decimal price)
    {
        try
        {
            return DcaPlanner.Plan(config, price, Rules);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private int RequiredHistoryMinutes()
    {
        // DCA-17: the momentum rule compares with the close one window back.
        var impulse = Config.Dynamics?.ImpulseTrailing is { Condition: null } momentum ? momentum.WindowMinutes + 1 : 0;
        impulse = Math.Max(impulse, Retest is { ImpulsePct: not null } retest ? retest.ImpulseWindowMinutes + 1 : 0);
        try
        {
            return Math.Max(impulse, GateFactory.RequiredHistoryMinutes(GateFactory.Create(Config)));
        }
        catch (NotSupportedException)
        {
            return impulse;
        }
    }

    // ===================================================================================== rules 2/3: base order

    private void PlaceBaseOrder(decimal quantity, OrderKind kind)
    {
        var orderRef = NextRef(OrderRole.Base, 0);
        Place(orderRef, EntrySide, kind, kind == OrderKind.Limit ? State.LastPrice : null, quantity, reduceOnly: false);
        if (kind == OrderKind.Limit)
        {
            var timeoutAt = _now.AddSeconds(Config.BaseOrder.LimitTimeoutSec);
            UpdateCycle(c => c with { BaseTimeoutAt = timeoutAt });
            Emit(new ScheduleTimer(timeoutAt, $"base-timeout:{orderRef}"));
        }
        else
        {
            UpdateCycle(c => c with { BaseTimeoutAt = null });
        }
    }

    private void ProcessDueTimers()
    {
        if (Cycle is { Phase: CyclePhase.BaseOrderPending, BaseTimeoutAt: { } due, BaseRepricePending: false } && _now >= due)
        {
            OnBaseTimeout();
        }
    }

    /// <summary>Rule 2.</summary>
    private void OnBaseTimeout()
    {
        var cycle = Cycle!;
        UpdateCycle(c => c with { BaseTimeoutAt = null });

        var working = cycle.Orders.Where(o => o.Ref.Role == OrderRole.Base && o.IsWorking).ToList();
        foreach (var order in working)
        {
            RequestCancel(order.Ref);
        }

        var filled = BaseFilledQuantity(Cycle!);
        if (filled > 0 && filled >= Rules.MinQty)
        {
            Journal(JournalLevel.Info, BotJournalEventType.BaseOrderFilled,
                "Basisorder nur teilweise gefüllt – der Rest wird storniert, der Zyklus läuft mit der gefüllten Menge.",
                ("filled", filled), ("target", cycle.BaseTargetQuantity));
            OnBaseCompleted();
            return;
        }

        UpdateCycle(c => c with { BaseRepricePending = true });
        if (working.Count == 0)
        {
            RepriceBaseOrder();
        }
    }

    private void RepriceBaseOrder()
    {
        var cycle = Cycle!;
        var remaining = cycle.BaseTargetQuantity - BaseFilledQuantity(cycle);
        UpdateCycle(c => c with { BaseRepricePending = false });
        if (remaining <= 0)
        {
            OnBaseCompleted();
            return;
        }

        if (cycle.BaseReprices < Config.BaseOrder.MaxReprices)
        {
            var reprices = cycle.BaseReprices + 1;
            UpdateCycle(c => c with { BaseReprices = reprices });
            Journal(JournalLevel.Info, BotJournalEventType.BaseOrderRepriced,
                $"Basisorder nicht gefüllt – neu zum aktuellen Preis platziert ({reprices}/{Config.BaseOrder.MaxReprices}).",
                ("price", State.LastPrice), ("quantity", remaining));
            PlaceBaseOrder(remaining, OrderKind.Limit);
        }
        else
        {
            Journal(JournalLevel.Info, BotJournalEventType.BaseOrderRepriced,
                "Basisorder nach allen Neubepreisungen nicht gefüllt – wird als Markt-Order platziert.", ("quantity", remaining));
            PlaceBaseOrder(remaining, OrderKind.Market);
        }
    }

    private void RetryBaseOrder()
    {
        var cycle = Cycle!;
        var remaining = cycle.BaseTargetQuantity - BaseFilledQuantity(cycle);
        UpdateCycle(c => c with { BaseRetryPending = false });
        Journal(JournalLevel.Info, BotJournalEventType.BaseOrderRetry, $"Basisorder wird erneut platziert (Versuch {cycle.BaseRejects + 1}).",
            ("quantity", remaining));
        PlaceBaseOrder(remaining, Config.BaseOrder.OrderType == DcaOrderType.Limit ? OrderKind.Limit : OrderKind.Market);
    }

    /// <summary>Rule 3: anchor = base fill price; ladder, stop loss, averaging orders, take profit.</summary>
    private void OnBaseCompleted()
    {
        var cycle = Cycle!;
        var baseOrders = cycle.Orders.Where(o => o.Ref.Role == OrderRole.Base && o.FilledQuantity > 0).ToList();
        var baseQuantity = baseOrders.Sum(o => o.FilledQuantity);
        var baseNotional = baseOrders.Sum(o => o.FilledQuantity * o.AverageFillPrice);
        var anchor = baseNotional / baseQuantity;

        // DCA-23: the ladder ends just before the stop's level - else the configured one (journaled).
        var config = ScaledConfig(cycle.MarginScale);
        var toLevel = Config.StopLoss.Enabled && LevelSl is { Ladder: LevelLadder.ToLevel };
        var fit = toLevel ? LevelStopLoss.FitLadder(LevelSl!, config, State.LastMarketContext, anchor, Rules, out _) : null;
        DcaPlan plan;
        try
        {
            plan = fit?.Plan ?? DcaPlanner.Plan(config, anchor, Rules);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            SetError($"Die Order-Leiter kann nicht berechnet werden: {ex.Message}");
            return;
        }

        var ladder = plan.Orders.Skip(1).Select(o => new LadderLevel(o.Index, o.Price, o.Quantity)).ToImmutableList();
        var maxQuantity = baseQuantity + ladder.Sum(l => l.Quantity);
        var maxWeightedAverage = (baseNotional + ladder.Sum(l => l.Price * l.Quantity)) / maxQuantity;

        UpdateCycle(c => c with
        {
            Phase = CyclePhase.InPosition,
            AnchorPrice = anchor,
            MaxWeightedAveragePrice = maxWeightedAverage,
            Ladder = ladder,
            LadderCoveragePct = fit?.CoveragePct,
            BaseTimeoutAt = null,
            BaseRepricePending = false,
            BaseRetryPending = false,
            TrailingStopExtreme = anchor
        });
        var ladderNote = fit != null
            ? $" Leiter bis zum Level: Abdeckung {F(Math.Round(fit.CoveragePct, 2))} %, MOs bis {F(plan.LastOrder.Price)} über {fit.Stop.Text} {F(fit.Stop.LevelPrice)}."
            : toLevel ? " Leiter passt nicht über das Level – feste Leiter." : string.Empty;
        Journal(JournalLevel.Info, BotJournalEventType.BaseOrderFilled, $"Basisorder gefüllt bei {F(anchor)}.{ladderNote}",
            ("anchor", anchor), ("quantity", baseQuantity), ("levels", ladder.Count), ("maxWeightedAverage", maxWeightedAverage));

        if (Config.StopLoss.Enabled)
        {
            var levelStop = fit?.Stop ?? (LevelSl is { } levelSl
                ? LevelStopLoss.Select(levelSl, Direction, State.LastMarketContext, plan.LastOrder.Price, maxWeightedAverage, plan.LastOrder.LiquidationPrice,
                    Rules.TickSize)
                : null);
            if (levelStop != null)
            {
                UpdateCycle(c => c with { StopLossLevel = levelStop });
                SetStopLoss(levelStop.Price, $"unter {levelStop.Text}");
            }
            else
            {
                if (LevelSl != null)
                {
                    Journal(JournalLevel.Info, BotJournalEventType.StopLossUpdated,
                        "Kein Level hinter der Leiter – Stop Loss in Prozent wie ohne „SL am Level“.");
                }

                SetStopLoss(RegularStopLossPrice());
            }
        }

        // I3: the first ladder follows the averaging condition as known at the last candle close.
        if (Config.Averaging.Condition is { Mode: AveragingConditionMode.PlaceWhileTrue } && AveragingConditionDecision() is { } decision
            && decision.Decision.Status != GateStatus.Open)
        {
            UpdateCycle(c => c with { AveragingWithheld = true });
            JournalWithheld(decision.Spec, MaintainAveragingOrders());
        }
        else
        {
            MaintainAveragingOrders();
        }

        UpdateLevelTakeProfit(start: true);
        RefreshTakeProfit();
    }

    // ===================================================================================== rule 4/5: fills

    private void OnEntryFill(BotOrderState order, decimal delta, decimal deltaNotional, bool completely)
    {
        UpdateCycle(c => c with
        {
            PositionQuantity = c.PositionQuantity + delta,
            PositionNotional = c.PositionNotional + deltaNotional,
            MaxPositionQuantity = Math.Max(c.MaxPositionQuantity, c.PositionQuantity + delta),
            EntryQuantity = c.EntryQuantity + delta,
            EntryNotional = c.EntryNotional + deltaNotional
        });

        if (order.Ref.Role == OrderRole.Base)
        {
            if (Cycle!.Phase == CyclePhase.BaseOrderPending)
            {
                if (BaseFilledQuantity(Cycle) >= Cycle.BaseTargetQuantity)
                {
                    OnBaseCompleted();
                }
            }
            else if (Cycle.Phase == CyclePhase.InPosition)
            {
                // A late fill of a base remainder that was already being cancelled.
                UpdateLevelTakeProfit(start: false);
                RefreshTakeProfit();
                RefreshStopLossAfterAveraging();
            }

            return;
        }

        if (completely)
        {
            SetLevelStatus(order.Ref.Index, LadderLevelStatus.Filled);
            UpdateCycle(c => c with { AveragingOrdersFilled = c.AveragingOrdersFilled + 1 });
            Journal(JournalLevel.Info, BotJournalEventType.AveragingOrderFilled,
                $"MO {order.Ref.Index} gefüllt – neuer Durchschnittspreis {F(Cycle!.AveragePrice)}.",
                ("level", order.Ref.Index), ("averagePrice", Cycle!.AveragePrice), ("quantity", Cycle.PositionQuantity));
        }

        if (Cycle!.Phase != CyclePhase.InPosition)
        {
            return;
        }

        RefreshTakeProfitAfterFill();
        if (completely)
        {
            MaintainAveragingOrders();
        }
    }

    /// <summary>Rule 4. With a level TP (DCA-21) the stop moves first - the TP's RR counts against the new stop.</summary>
    private void RefreshTakeProfitAfterFill()
    {
        if (LevelTp == null)
        {
            RefreshTakeProfit();
            RefreshStopLossAfterAveraging();
            return;
        }

        RefreshStopLossAfterAveraging();
        UpdateLevelTakeProfit(start: false);
        RefreshTakeProfit();
    }

    private void OnExitFill(BotOrderState order, decimal delta, decimal fillPrice, bool completely)
    {
        var cycle = Cycle!;
        var closedQuantity = Math.Min(delta, cycle.PositionQuantity);
        var average = cycle.AveragePrice;
        var remaining = cycle.PositionQuantity - closedQuantity;
        UpdateCycle(c => c with
        {
            RealizedGross = c.RealizedGross + Dir * closedQuantity * (fillPrice - average),
            PositionQuantity = remaining,
            PositionNotional = average * remaining
        });

        if (remaining <= 0)
        {
            CloseCycle(order.Ref.Role == OrderRole.TakeProfit ? CloseReason.TakeProfit : cycle.PendingCloseReason ?? CloseReason.External, fillPrice);
            return;
        }

        // An entry fill raced the market close: close what is left.
        if (order.Ref.Role == OrderRole.Close && completely && Cycle!.Phase == CyclePhase.Closing)
        {
            IssueClose(Cycle.PendingCloseReason ?? CloseReason.External, Cycle.StopAfterClose);
        }
    }

    // ===================================================================================== averaging orders

    /// <summary>Keeps up to "Limit aktiver Orders" averaging orders working, in ladder order; levels outside the price
    /// range or behind the stop loss are skipped for good. With an averaging condition (I3): nothing on the book in
    /// market mode; in place-while-true mode the levels that would rest are held back while the condition fails.</summary>
    /// <returns>The levels held back now (place-while-true, condition failing); empty otherwise.</returns>
    private IReadOnlyList<int> MaintainAveragingOrders()
    {
        if (Cycle is not { Phase: CyclePhase.InPosition } cycle || State.Status is BotStatus.Error or BotStatus.Stopping or BotStatus.Stopped)
        {
            return [];
        }

        var condition = Config.Averaging.Condition;
        if (condition?.Mode == AveragingConditionMode.MarketAfterLevel)
        {
            return []; // bought at candle closes only (ApplyAveragingCondition)
        }

        var held = new List<int>();
        var active = cycle.Orders.Count(o => o.Ref.Role == OrderRole.Averaging && o.IsWorking);
        foreach (var level in cycle.Ladder.Where(l => l.Status == LadderLevelStatus.Pending).OrderBy(l => l.Index))
        {
            if (active >= Config.Averaging.MaxActive)
            {
                break;
            }

            if (SkipReason(level) is { } skipReason)
            {
                SkipLevel(level, skipReason);
                continue;
            }

            // A withdrawn order whose cancel isn't confirmed yet still occupies the level (never two orders for one).
            if (Cycle!.Orders.Any(o => o.Ref.Role == OrderRole.Averaging && o.Ref.Index == level.Index && o.IsActive))
            {
                active++;
                continue;
            }

            if (Cycle.AveragingWithheld)
            {
                SetLevelFlags(level.Index, heldBack: true);
                held.Add(level.Index);
                active++;
                continue;
            }

            Place(NextRef(OrderRole.Averaging, level.Index), EntrySide, OrderKind.Limit, level.Price, level.Quantity, reduceOnly: false);
            SetLevelStatus(level.Index, LadderLevelStatus.Placed);
            active++;
        }

        return held;
    }

    private string? SkipReason(LadderLevel level)
        => level.Quantity <= 0 ? "Menge nach Rundung 0"
            : IsBeyondStopLoss(level.Price) ? "liegt hinter dem Stop Loss"
            : IsOutsidePriceRange(level.Price) ? "liegt außerhalb der Preisspanne"
            : null;

    private void SkipLevel(LadderLevel level, string reason)
    {
        SetLevelStatus(level.Index, LadderLevelStatus.Skipped);
        Journal(JournalLevel.Info, BotJournalEventType.AveragingOrderSkipped, $"MO {level.Index} wird übersprungen ({reason}).",
            ("level", level.Index), ("price", level.Price));
    }

    // ===================================================================================== I3: averaging condition

    /// <summary>
    /// At every candle close of a cycle in position (I3, ARCHITEKTUR §9.6). Place-while-true: levels held back that
    /// the candle reached are noted (missed unless filled later), then the orders are withdrawn (condition failing) or
    /// placed again (holding again). Market-after-level: every level the close reached is bought at market while the
    /// condition holds, otherwise held back.
    /// </summary>
    private void ApplyAveragingCondition(Candle candle)
    {
        if (Config.Averaging.Condition is not { } condition || Cycle is not { Phase: CyclePhase.InPosition }
                                                           || State.Status is BotStatus.Error or BotStatus.Stopping or BotStatus.Stopped
                                                           || AveragingConditionDecision() is not { } decision)
        {
            return;
        }

        var holds = decision.Decision.Status == GateStatus.Open;
        if (condition.Mode == AveragingConditionMode.MarketAfterLevel)
        {
            BuyReachedLevels(holds, decision.Spec, candle.Close);
            return;
        }

        // The orders were off the book during this candle: every placeable level it reached is missed for now.
        if (Cycle!.AveragingWithheld)
        {
            var extreme = Dir > 0 ? candle.Low : candle.High;
            foreach (var level in Cycle.Ladder.Where(l => l is { Status: LadderLevelStatus.Pending, ReachedWhileHeldBack: false }
                                                          && Dir * (extreme - l.Price) <= 0 && SkipReason(l) == null).ToList())
            {
                SetLevelFlags(level.Index, heldBack: true, reached: true);
            }
        }

        if (!holds)
        {
            var withdrawn = new List<int>();
            foreach (var order in Cycle.Orders.Where(o => o.Ref.Role == OrderRole.Averaging && o.IsWorking && o.FilledQuantity == 0).ToList())
            {
                RequestCancel(order.Ref);
                SetLevelStatus(order.Ref.Index, LadderLevelStatus.Pending);
                SetLevelFlags(order.Ref.Index, heldBack: true);
                withdrawn.Add(order.Ref.Index);
            }

            var wasWithheld = Cycle.AveragingWithheld;
            UpdateCycle(c => c with { AveragingWithheld = true });
            var held = withdrawn.Concat(MaintainAveragingOrders()).Distinct().Order().ToList();
            if (!wasWithheld)
            {
                JournalWithheld(decision.Spec, held);
            }

            return;
        }

        if (Cycle.AveragingWithheld)
        {
            UpdateCycle(c => c with { AveragingWithheld = false });
            Journal(JournalLevel.Info, BotJournalEventType.AveragingOrderReleased,
                $"Nachkauf-Bedingung erfüllt ({decision.Spec.Text}) – MOs werden wieder platziert.", ("condition", decision.Spec.Text));
            MaintainAveragingOrders();
        }
    }

    /// <summary>Market-after-level: levels in ladder order whose price the close reached (Long: close ≤ level).</summary>
    private void BuyReachedLevels(bool holds, IndicatorGateSpec spec, decimal close)
    {
        var bought = new List<int>();
        var held = new List<int>();
        foreach (var level in Cycle!.Ladder.Where(l => l.Status == LadderLevelStatus.Pending).OrderBy(l => l.Index).ToList())
        {
            if (SkipReason(level) is { } skipReason)
            {
                SkipLevel(level, skipReason);
                continue;
            }

            if (Dir * (close - level.Price) > 0)
            {
                break; // not reached - the deeper levels neither
            }

            if (holds)
            {
                Place(NextRef(OrderRole.Averaging, level.Index), EntrySide, OrderKind.Market, null, level.Quantity, reduceOnly: false);
                SetLevelStatus(level.Index, LadderLevelStatus.Placed);
                bought.Add(level.Index);
            }
            else if (!level.HeldBack)
            {
                SetLevelFlags(level.Index, heldBack: true, reached: true);
                held.Add(level.Index);
            }
        }

        if (bought.Count > 0)
        {
            Journal(JournalLevel.Info, BotJournalEventType.AveragingOrderReleased,
                $"MO {string.Join(", ", bought)} zum Markt nachgekauft (Level erreicht, {spec.Text} erfüllt).",
                ("levels", string.Join(",", bought)), ("condition", spec.Text));
        }

        if (held.Count > 0)
        {
            Journal(JournalLevel.Info, BotJournalEventType.AveragingOrderHeldBack,
                $"MO {string.Join(", ", held)} zurückgehalten (Level erreicht, {spec.Text} nicht erfüllt).",
                ("levels", string.Join(",", held)), ("condition", spec.Text));
        }
    }

    /// <summary>The averaging condition and its decision at the last candle close; null (and the bot in error) when it
    /// can't be read - the validator rejects that before a start.</summary>
    private (IndicatorGateSpec Spec, GateDecision Decision)? AveragingConditionDecision()
    {
        if (Config.Averaging.Condition is not { } condition)
        {
            return null;
        }

        if (IndicatorGates.TryParse(condition.Gate, out var errors) is not { } spec)
        {
            SetError($"Nachkauf-Bedingung ungültig: {string.Join(" ", errors)}");
            return null;
        }

        return (spec, spec.CreateGate().Evaluate(new GateContext(_now, State.LastPrice, State.RecentCloses, State.LastMarketContext)));
    }

    private void JournalWithheld(IndicatorGateSpec spec, IReadOnlyList<int> levels)
        => Journal(JournalLevel.Info, BotJournalEventType.AveragingOrderHeldBack,
            levels.Count > 0
                ? $"MO {string.Join(", ", levels)} zurückgehalten ({spec.Text} nicht erfüllt)."
                : $"Nachkauf-Bedingung nicht erfüllt ({spec.Text}) – keine MO im Buch.",
            ("levels", string.Join(",", levels)), ("condition", spec.Text));

    private void SetLevelFlags(int index, bool heldBack = false, bool reached = false)
        => UpdateCycle(c =>
        {
            var position = c.Ladder.FindIndex(l => l.Index == index);
            if (position < 0)
            {
                return c;
            }

            var level = c.Ladder[position];
            return c with
            {
                Ladder = c.Ladder.SetItem(position, level with { HeldBack = level.HeldBack || heldBack, ReachedWhileHeldBack = level.ReachedWhileHeldBack || reached })
            };
        });

    private bool IsBeyondStopLoss(decimal price)
        => Cycle?.StopLossPrice is { } stopLoss && Dir * (price - stopLoss) <= 0;

    private bool IsOutsidePriceRange(decimal price)
        => (Config.Risk.MinPrice is { } min && price < min) || (Config.Risk.MaxPrice is { } max && price > max);

    /// <summary>After the stop loss moved closer: averaging orders behind it can never fill - cancel and skip them.</summary>
    private void CancelLevelsBeyondStopLoss()
    {
        var cycle = Cycle!;
        var affected = cycle.Ladder.Where(l => l.Status is LadderLevelStatus.Pending or LadderLevelStatus.Placed && IsBeyondStopLoss(l.Price)).ToList();
        foreach (var level in affected)
        {
            foreach (var order in Cycle!.Orders.Where(o => o.Ref.Role == OrderRole.Averaging && o.Ref.Index == level.Index && o.IsWorking))
            {
                RequestCancel(order.Ref);
            }

            SetLevelStatus(level.Index, LadderLevelStatus.Skipped);
        }

        if (affected.Count > 0)
        {
            Journal(JournalLevel.Info, BotJournalEventType.AveragingOrderSkipped,
                $"MO {string.Join(", ", affected.Select(l => l.Index))} liegt hinter dem Stop Loss und wird storniert.",
                ("levels", string.Join(",", affected.Select(l => l.Index))));
        }
    }

    // ===================================================================================== take profit

    /// <summary>Brings the take profit in line with the current position and config (rules 3/4/10): resting
    /// reduce-only limit order (regular + limit), native position stop (regular + market) or engine-managed trailing.</summary>
    private void RefreshTakeProfit(bool force = false)
    {
        if (Cycle is not { Phase: CyclePhase.InPosition } cycle || cycle.PositionQuantity <= 0)
        {
            return;
        }

        var tp = Config.TakeProfit;
        var reference = DcaPriceRules.TakeProfitReference(tp, cycle.AveragePrice, cycle.AnchorPrice ?? cycle.AveragePrice);
        var level = LevelTp != null ? cycle.TakeProfitLevel : null;
        var price = level?.Price ?? DcaPriceRules.TakeProfitPrice(Direction, reference, DcaPriceRules.TakeProfitPct(tp), Rules.TickSize);
        var quantity = cycle.PositionQuantity;
        // DCA-17: while an impulse is watched or ridden the TP is only virtual - a limit would fill at the first touch.
        var resting = cycle.TakeProfitPhase == TakeProfitPhase.Resting;
        var useLimitOrder = resting && tp.Mode == TakeProfitMode.Regular && tp.OrderType == DcaOrderType.Limit;
        var usePositionStop = resting && tp.Mode == TakeProfitMode.Regular && tp.OrderType == DcaOrderType.Market;

        var working = cycle.Orders.Where(o => o.Ref.Role == OrderRole.TakeProfit && o.IsWorking).ToList();
        if (useLimitOrder)
        {
            var current = working.LastOrDefault();
            var upToDate = current != null && current.Price == price && current.Quantity - current.FilledQuantity == quantity;
            if (!upToDate || force)
            {
                foreach (var order in working)
                {
                    RequestCancel(order.Ref);
                }

                Place(NextRef(OrderRole.TakeProfit, 0), ExitSide, OrderKind.Limit, price, quantity, reduceOnly: true);
            }
        }
        else
        {
            foreach (var order in working)
            {
                RequestCancel(order.Ref);
            }
        }

        if (usePositionStop && (cycle.PositionTakeProfitStop != price || force))
        {
            Emit(new SetPositionStop(PositionStopKind.TakeProfit, price));
            UpdateCycle(c => c with { PositionTakeProfitStop = price });
        }
        else if (!usePositionStop && cycle.PositionTakeProfitStop != null)
        {
            ClearPositionStop(PositionStopKind.TakeProfit);
        }

        var previous = cycle.TakeProfitPrice;
        UpdateCycle(c => c with { TakeProfitPrice = price, TakeProfitRetryPending = false });
        if (previous != price)
        {
            Journal(JournalLevel.Info, BotJournalEventType.TakeProfitUpdated,
                tp.Mode == TakeProfitMode.Trailing ? $"Trailing Take Profit aktiviert sich ab {F(price)}."
                : level != null ? $"Take Profit bei {F(price)} ({level.Text})."
                : $"Take Profit bei {F(price)}.",
                ("previous", previous), ("price", price), ("quantity", quantity));
        }
    }

    /// <summary>
    /// DCA-21, §9.8 B: chooses the take profit's level for the current average and stop - at the base fill, every candle
    /// close and every fill, only while the TP rests (watched or ridden it stays). A level found moves the TP throttled;
    /// none found keeps the level TP there is, else the percentage TP stays (with the fallback "kein Start" the start
    /// check made sure there was one - a level can still vanish until the base fills).
    /// </summary>
    /// <param name="start">The base order just filled: the level becomes the cycle's start level.</param>
    /// <returns>The TP's level or price changed.</returns>
    private bool UpdateLevelTakeProfit(bool start)
    {
        if (LevelTp is not { } levelTp || Cycle is not { Phase: CyclePhase.InPosition, TakeProfitPhase: TakeProfitPhase.Resting } cycle
                                        || cycle.PositionQuantity <= 0 || State.Status is BotStatus.Error or BotStatus.Stopping or BotStatus.Stopped)
        {
            return false;
        }

        var average = cycle.AveragePrice;
        var price = State.LastPrice ?? average;
        var target = cycle.StopLossPrice is { } stop
            ? LevelTakeProfit.Select(levelTp, Direction, State.LastMarketContext, average, stop, price, Rules.TickSize)
            : null;
        var current = cycle.TakeProfitLevel;
        var next = current;
        if (target != null)
        {
            if (current == null)
            {
                next = target;
            }
            else
            {
                var moved = LevelTakeProfit.Throttle(levelTp, Direction, current.Price, target.Price, price, Rules.TickSize);
                next = moved == current.Price ? current
                    : moved == target.Price ? target
                    : target with { Price = moved, Rr = LevelTakeProfit.Rr(Direction, moved, average, cycle.StopLossPrice!.Value) };
            }
        }
        else if (start)
        {
            Journal(JournalLevel.Info, BotJournalEventType.TakeProfitUpdated,
                $"Kein Level mit RR ≥ {F(levelTp.RrMin)} – Take Profit in Prozent wie ohne „TP am Level“.");
        }

        if (start)
        {
            UpdateCycle(c => c with { TakeProfitLevel = next, StartLevel = next });
            return true;
        }

        if (next == current)
        {
            return false;
        }

        UpdateCycle(c => c with { TakeProfitLevel = next });
        return true;
    }

    private void UpdateTrailingTakeProfit(decimal price)
    {
        var tp = Config.TakeProfit;
        var cycle = Cycle!;
        if (tp.Mode != TakeProfitMode.Trailing || cycle.PositionQuantity <= 0 || cycle.TakeProfitPrice is not { } activation)
        {
            return;
        }

        if (!cycle.TrailingTakeProfitArmed)
        {
            if (Dir * (price - activation) >= 0)
            {
                UpdateCycle(c => c with { TrailingTakeProfitArmed = true, TrailingTakeProfitExtreme = price });
                Journal(JournalLevel.Info, BotJournalEventType.TrailingTakeProfitArmed, $"Trailing Take Profit aktiv ab {F(price)}.",
                    ("activation", activation), ("price", price));
            }

            return;
        }

        var extreme = Dir > 0 ? Math.Max(cycle.TrailingTakeProfitExtreme ?? price, price) : Math.Min(cycle.TrailingTakeProfitExtreme ?? price, price);
        if (extreme != cycle.TrailingTakeProfitExtreme)
        {
            UpdateCycle(c => c with { TrailingTakeProfitExtreme = extreme });
        }

        var trigger = extreme * (1 - Dir * (tp.TrailingDeviationPct ?? 0) / 100);
        if (Dir * (price - trigger) <= 0)
        {
            IssueClose(CloseReason.TrailingTakeProfit, null);
        }
    }

    // ===================================================================================== DCA-17: impulse trailing

    /// <summary>
    /// At every candle close of a cycle in position (ARCHITEKTUR §9.7 A/B): the impulse with hysteresis, then the TP
    /// phase - an impulse in the approach zone takes the TP off the book, one that ends before the TP puts it back; a ride
    /// ends when the impulse fades or its maximum duration passed.
    /// </summary>
    private void ApplyImpulse(decimal close)
    {
        if (Config.Dynamics?.ImpulseTrailing is not { } impulse || Cycle is not { Phase: CyclePhase.InPosition } cycle
                                                                || State.Status is BotStatus.Error or BotStatus.Stopping or BotStatus.Stopped)
        {
            return;
        }

        var active = ImpulseHolds(impulse, cycle.ImpulseActive);
        if (active != cycle.ImpulseActive)
        {
            UpdateCycle(c => c with { ImpulseActive = active });
        }

        switch (Cycle!.TakeProfitPhase)
        {
            case TakeProfitPhase.Resting when active && InApproachZone(impulse, close):
                StartWatching(impulse);
                break;
            case TakeProfitPhase.Watching when !active:
                StopWatching();
                break;
            case TakeProfitPhase.Watching when Cycle.TakeProfitPrice is { } tp && Dir * (close - tp) >= 0:
                StartRide(close);
                break;
            case TakeProfitPhase.Riding when !active:
                EndRide(ImpulseExit.Fade, close);
                break;
            case TakeProfitPhase.Riding when RideExpired(impulse):
                EndRide(ImpulseExit.MaxDuration, close);
                break;
        }
    }

    /// <summary>On every price: the TP reached while watched starts the ride; in the ride the best price is followed and a
    /// pullback by the deviation (or the maximum duration) ends it. The floor is the exchange's stop.</summary>
    private void UpdateImpulseRide(decimal price)
    {
        if (Config.Dynamics?.ImpulseTrailing is not { } impulse || Cycle is not { } cycle)
        {
            return;
        }

        if (cycle.TakeProfitPhase == TakeProfitPhase.Watching && cycle.TakeProfitPrice is { } tp && Dir * (price - tp) >= 0)
        {
            StartRide(price);
            return;
        }

        if (cycle.TakeProfitPhase != TakeProfitPhase.Riding)
        {
            return;
        }

        var extreme = Dir > 0 ? Math.Max(cycle.TrailingTakeProfitExtreme ?? price, price) : Math.Min(cycle.TrailingTakeProfitExtreme ?? price, price);
        if (extreme != cycle.TrailingTakeProfitExtreme)
        {
            UpdateCycle(c => c with { TrailingTakeProfitExtreme = extreme });
        }

        var trigger = extreme * (1 - Dir * impulse.DeviationPct / 100);
        if (Dir * (price - trigger) <= 0)
        {
            EndRide(ImpulseExit.Pullback, price);
        }
        else if (RideExpired(impulse))
        {
            EndRide(ImpulseExit.MaxDuration, price);
        }
    }

    /// <summary>An impulse as of the last candle close: the indicator condition holds, or the momentum reached the rise
    /// (and, once running, stays above the fade threshold).</summary>
    private bool ImpulseHolds(ImpulseTrailingSettings impulse, bool wasActive)
    {
        if (impulse.Condition is { } condition)
        {
            if (IndicatorGates.TryParse(condition, out var errors) is not { } spec)
            {
                SetError($"Impuls-Bedingung ungültig: {string.Join(" ", errors)}");
                return false;
            }

            return spec.CreateGate().Evaluate(new GateContext(_now, State.LastPrice, State.RecentCloses, State.LastMarketContext)).Status == GateStatus.Open;
        }

        return MomentumPct(impulse.WindowMinutes) is { } move && move >= (wasActive ? impulse.FadePct : impulse.RisePct);
    }

    /// <summary>The last close against the close one window earlier, in the trade's direction (Long: rise), in %; null
    /// without enough history - like the pump/dump protection.</summary>
    private decimal? MomentumPct(int windowMinutes)
    {
        var closes = State.RecentCloses;
        if (closes.Count < 2)
        {
            return null;
        }

        var latest = closes[^1];
        var referenceTime = latest.CloseTime.AddMinutes(-windowMinutes);
        for (var i = closes.Count - 2; i >= 0; i--)
        {
            if (closes[i].CloseTime <= referenceTime)
            {
                return closes[i].Close > 0 ? Dir * (latest.Close / closes[i].Close - 1) * 100 : null;
            }
        }

        return null;
    }

    /// <summary>Not yet at the TP, but at least the approach share of the way from the TP's reference price to it.</summary>
    private bool InApproachZone(ImpulseTrailingSettings impulse, decimal price)
    {
        var cycle = Cycle!;
        if (cycle.TakeProfitPrice is not { } tp)
        {
            return false;
        }

        var reference = DcaPriceRules.TakeProfitReference(Config.TakeProfit, cycle.AveragePrice, cycle.AnchorPrice ?? cycle.AveragePrice);
        var distance = Dir * (tp - reference);
        var covered = Dir * (price - reference);
        return distance > 0 && covered < distance && covered >= distance * (1 - impulse.ApproachPct / 100);
    }

    private void StartWatching(ImpulseTrailingSettings impulse)
    {
        UpdateCycle(c => c with { TakeProfitPhase = TakeProfitPhase.Watching });
        RefreshTakeProfit();
        var tp = Cycle!.TakeProfitPrice ?? 0m;
        Journal(JournalLevel.Info, BotJournalEventType.ImpulseWatching,
            $"Impuls erkannt ({ImpulseText(impulse)}) – Take Profit {F(tp)} aus dem Buch, der Bot wartet auf den TP.", ("takeProfit", tp));
    }

    private void StopWatching()
    {
        UpdateCycle(c => c with { TakeProfitPhase = TakeProfitPhase.Resting });
        RefreshTakeProfit(force: true);
        Journal(JournalLevel.Info, BotJournalEventType.ImpulseWatching, "Impuls vorbei vor dem Take Profit – Take Profit wieder im Buch.",
            ("takeProfit", Cycle!.TakeProfitPrice));
    }

    /// <summary>The TP reached in the impulse: averaging ends (decided 2026-10-28 - over the TP nothing is averaged), the
    /// floor stop goes to the exchange (a higher trailing stop loss stays), the bot follows the price from here.</summary>
    private void StartRide(decimal price)
    {
        var cycle = Cycle!;
        var impulse = Config.Dynamics!.ImpulseTrailing!;
        var tp = cycle.TakeProfitPrice!.Value;

        var dropped = cycle.Ladder.Where(l => l.Status is LadderLevelStatus.Pending or LadderLevelStatus.Placed).Select(l => l.Index).ToList();
        foreach (var index in dropped)
        {
            foreach (var order in Cycle!.Orders.Where(o => o.Ref.Role == OrderRole.Averaging && o.Ref.Index == index && o.IsWorking).ToList())
            {
                RequestCancel(order.Ref);
            }

            SetLevelStatus(index, LadderLevelStatus.Skipped);
        }

        // DCA-21: with a level TP the floor is the level itself (minus the buffer), never beyond the TP.
        var floor = DcaPriceRules.StopLossPrice(Direction, cycle.TakeProfitLevel?.LevelPrice ?? tp, impulse.FloorBufferPct, Rules.TickSize);
        if (Dir * (floor - tp) > 0)
        {
            floor = tp;
        }

        if (Cycle!.StopLossPrice is { } current && Dir * (current - floor) > 0)
        {
            floor = current;
        }

        var ride = new ImpulseRide(_now, tp, floor, Cycle.PositionQuantity, Cycle.AveragePrice, Cycle.RealizedGross, Cycle.Fees);
        UpdateCycle(c => c with { TakeProfitPhase = TakeProfitPhase.Riding, Ride = ride, TrailingTakeProfitExtreme = price });
        if (Cycle!.StopLossPrice != floor)
        {
            Emit(new SetPositionStop(PositionStopKind.StopLoss, floor));
            UpdateCycle(c => c with { StopLossPrice = floor });
        }

        Journal(JournalLevel.Info, BotJournalEventType.ImpulseRideStarted,
            $"Take Profit {F(tp)} im Impuls erreicht – der Bot folgt dem Kurs, Boden-Stop bei {F(floor)}."
            + (dropped.Count > 0 ? $" MO {string.Join(", ", dropped)} entfallen." : string.Empty),
            ("takeProfit", tp), ("floor", floor), ("price", price), ("levels", string.Join(",", dropped)));
    }

    private void EndRide(ImpulseExit exit, decimal price)
    {
        UpdateCycle(c => c with { RideExit = exit });
        Journal(JournalLevel.Info, BotJournalEventType.ImpulseRideEnded, $"Impuls-Ritt beendet ({ExitText(exit)}) bei {F(price)}.",
            ("exit", exit), ("price", price), ("best", Cycle!.TrailingTakeProfitExtreme));
        IssueClose(CloseReason.ImpulseTrailing, null);
    }

    private bool RideExpired(ImpulseTrailingSettings impulse)
        => impulse.MaxRideMinutes is { } max && Cycle?.Ride is { } ride && _now >= ride.StartedAt.AddMinutes(max);

    /// <summary>What the regular TP would have made for the ride's quantity: closed at the TP price with the TP's fee
    /// (maker for a limit TP), funding as it was.</summary>
    private decimal RegularTakeProfitNet(DcaCycleState cycle, ImpulseRide ride)
    {
        var feeRate = Config.TakeProfit.OrderType == DcaOrderType.Limit ? Rules.MakerFeeRate : Rules.TakerFeeRate;
        return ride.RealizedGrossBefore + Dir * ride.Quantity * (ride.TakeProfitPrice - ride.AveragePrice)
               - ride.FeesBefore - ride.Quantity * ride.TakeProfitPrice * feeRate + cycle.Funding;
    }

    /// <summary>The impulse rule as a stable text (settings, not live values).</summary>
    private string ImpulseText(ImpulseTrailingSettings impulse)
        => impulse.Condition is { } condition && IndicatorGates.TryParse(condition, out _) is { } spec
            ? spec.Text
            : $"{(Dir > 0 ? "Anstieg" : "Fall")} ≥ {F(impulse.RisePct)} % in {impulse.WindowMinutes} min";

    private static string ExitText(ImpulseExit exit) => exit switch
    {
        ImpulseExit.Pullback => "Rücklauf vom besten Kurs",
        ImpulseExit.Fade => "Impuls abgeflacht",
        ImpulseExit.Floor => "Boden-Stop",
        _ => "maximale Ritt-Dauer"
    };

    // ===================================================================================== DCA-18: reentry after a pullback

    /// <summary>The newest settings: a change made during a cycle (ladder class, pending) already decides at its close,
    /// one made while waiting at once (ARCHITEKTUR §9.7 D: "gilt ab dem nächsten Zyklusende").</summary>
    private ReentrySettings? ReentryConfig => (State.PendingConfig ?? Config).Dynamics?.Reentry;

    /// <summary>After a profit close the next start waits for the pullback from <paramref name="exitPrice"/>.</summary>
    private void StartReentryWatch(ReentrySettings reentry, decimal exitPrice)
    {
        State = State with { Reentry = new ReentryWatch(exitPrice, _now), ReentryTotals = State.ReentryTotals ?? new ReentryTotals() };
        var level = DcaPriceRules.StopLossPrice(Direction, exitPrice, reentry.PullbackPct, Rules.TickSize);
        Journal(JournalLevel.Info, BotJournalEventType.ReentryWaiting,
            $"Verkauf bei {F(exitPrice)} – wartet auf Rücksetzer {F(reentry.PullbackPct)} % ({F(level)}).", ("exitPrice", exitPrice), ("level", level));
    }

    /// <summary>A reentry wait blocks the start; switched off meanwhile it ends - the bot starts as without the block.</summary>
    private bool WaitsForReentry()
    {
        if (State.Reentry == null)
        {
            return false;
        }

        if (ReentryConfig != null)
        {
            return true;
        }

        State = State with { Reentry = null };
        Journal(JournalLevel.Info, BotJournalEventType.ReentryReleased, "Wiedereinstieg ausgeschaltet – der nächste Zyklus startet normal.");
        return false;
    }

    /// <summary>
    /// At every price and candle close while waiting (§9.7 C): the pullback by <c>P</c> arms the wait, from then on the
    /// extreme is followed and the reversal by <c>R</c> from it (or the condition at a candle close) releases the start.
    /// Before the pullback a run by <c>P</c> beyond the exit is recorded as a missed move. The time limit starts normally
    /// or is only noted, as configured.
    /// </summary>
    private void UpdateReentry(decimal price, bool candleClose)
    {
        if (State.Status is not (BotStatus.Running or BotStatus.Paused) || Cycle != null || !WaitsForReentry())
        {
            return;
        }

        var reentry = ReentryConfig!;
        var watch = State.Reentry!;
        var totals = State.ReentryTotals ?? new ReentryTotals();
        if (!watch.Armed)
        {
            var move = Dir * (price / watch.ExitPrice - 1) * 100; // in the trade's direction: Long up
            if (!watch.MissedMove && move >= reentry.PullbackPct)
            {
                watch = watch with { MissedMove = true };
                totals = totals with { MissedMoves = totals.MissedMoves + 1 };
                Journal(JournalLevel.Info, BotJournalEventType.ReentryWaiting,
                    $"Kurs ohne Rücksetzer {F(reentry.PullbackPct)} % {(Dir > 0 ? "über" : "unter")} dem Verkaufspreis ({F(price)}) – Bewegung verpasst, der Bot wartet weiter.",
                    ("price", price));
            }

            if (-move >= reentry.PullbackPct)
            {
                watch = watch with { Armed = true, Extreme = price };
                Journal(JournalLevel.Info, BotJournalEventType.ReentryArmed,
                    $"Rücksetzer {F(reentry.PullbackPct)} % erreicht bei {F(price)} – bereit, wartet auf Drehung {ReversalText(reentry)}.", ("price", price));
            }
        }
        else
        {
            watch = watch with { Extreme = Dir > 0 ? Math.Min(watch.Extreme ?? price, price) : Math.Max(watch.Extreme ?? price, price) };
        }

        State = State with { Reentry = watch, ReentryTotals = totals };

        if (watch.Armed && ReversalReached(reentry, watch, price, candleClose) is { } reversal)
        {
            ReleaseReentry(timeLimit: false, $"{reversal} – neuer Zyklus.");
            return;
        }

        if (reentry.MaxWaitMinutes is { } max && _now >= watch.Since.AddMinutes(max))
        {
            if (reentry.OnTimeout == ReentryTimeout.Start)
            {
                ReleaseReentry(timeLimit: true, $"Zeitlimit {max} min ohne Wiedereinstieg abgelaufen – der nächste Zyklus startet normal.");
            }
            else if (!watch.TimeLimitPassed)
            {
                State = State with { Reentry = watch with { TimeLimitPassed = true } };
                Journal(JournalLevel.Info, BotJournalEventType.ReentryWaiting, $"Zeitlimit {max} min erreicht – der Bot wartet weiter auf Rücksetzer und Drehung.");
            }
        }
    }

    /// <summary>The journal text of a reversal, or null while there is none.</summary>
    private string? ReversalReached(ReentrySettings reentry, ReentryWatch watch, decimal price, bool candleClose)
    {
        if (reentry.ReversalCondition is { } condition)
        {
            if (!candleClose)
            {
                return null;
            }

            if (IndicatorGates.TryParse(condition, out var errors) is not { } spec)
            {
                SetError($"Bedingung der Drehung ungültig: {string.Join(" ", errors)}");
                return null;
            }

            var holds = spec.CreateGate().Evaluate(new GateContext(_now, State.LastPrice, State.RecentCloses, State.LastMarketContext)).Status == GateStatus.Open;
            return holds ? $"Drehung bestätigt ({spec.Text}) bei {F(price)}" : null;
        }

        return watch.Extreme is { } extreme && Dir * (price / extreme - 1) * 100 >= reentry.ReversalPct
            ? $"Drehung {F(reentry.ReversalPct)} % vom {(Dir > 0 ? "Tief" : "Hoch")} {F(extreme)} bei {F(price)}"
            : null;
    }

    private void ReleaseReentry(bool timeLimit, string message)
    {
        var watch = State.Reentry!;
        var totals = State.ReentryTotals ?? new ReentryTotals();
        State = State with
        {
            Reentry = null,
            ReentryTotals = totals with
            {
                Reentries = totals.Reentries + (timeLimit ? 0 : 1),
                TimeLimitStarts = totals.TimeLimitStarts + (timeLimit ? 1 : 0),
                TotalWait = totals.TotalWait + (_now - watch.Since)
            }
        };
        Journal(JournalLevel.Info, BotJournalEventType.ReentryReleased, message, ("waited", _now - watch.Since));
    }

    private static string ReversalText(ReentrySettings reentry)
        => reentry.ReversalCondition is { } condition && IndicatorGates.TryParse(condition, out _) is { } spec
            ? $"({spec.Text})"
            : $"{F(reentry.ReversalPct)} %";

    // ===================================================================================== stop loss

    private decimal RegularStopLossPrice()
    {
        var cycle = Cycle!;
        var reference = Config.StopLoss.Reference == StopLossReference.MaxWeightedAverage
            ? cycle.MaxWeightedAveragePrice ?? cycle.AveragePrice
            : cycle.AveragePrice;
        return DcaPriceRules.StopLossPrice(Direction, reference, Config.StopLoss.Pct, Rules.TickSize);
    }

    /// <param name="why">DCA-22: the level ("unter Wochen-VWAP") or the break-even - in the journal after the price.</param>
    private void SetStopLoss(decimal price, string? why = null)
    {
        var previous = Cycle!.StopLossPrice;
        if (previous == price)
        {
            return;
        }

        Emit(new SetPositionStop(PositionStopKind.StopLoss, price));
        UpdateCycle(c => c with { StopLossPrice = price });
        Journal(JournalLevel.Info, BotJournalEventType.StopLossUpdated, why == null ? $"Stop Loss bei {F(price)}." : $"Stop Loss bei {F(price)} ({why}).",
            ("previous", previous), ("price", price));
    }

    /// <summary>DCA-22: the stop follows a level or the break-even - the percentage rules don't move it.</summary>
    private bool StopLossAtLevel => LevelSl != null && Cycle is { } cycle && (cycle.StopLossLevel != null || cycle.BreakEvenPrice != null);

    /// <summary>
    /// DCA-22, §9.8 C/D, at every candle close while the TP is not ridden: before the break-even the stop follows its level
    /// when that moved in the profit direction (still behind the ladder); at RR triggerRr it goes behind the highest usable
    /// level between break-even and price, else to the break-even - the open MOs are cancelled; after that the same rule at
    /// every close. Never back.
    /// </summary>
    private void UpdateLevelStopLoss(decimal close)
    {
        if (LevelSl is not { } levelSl || Cycle is not { Phase: CyclePhase.InPosition, StopLossPrice: { } current } cycle || cycle.PositionQuantity <= 0
            || cycle.TakeProfitPhase == TakeProfitPhase.Riding || State.Status is BotStatus.Error or BotStatus.Stopping or BotStatus.Stopped)
        {
            return;
        }

        var context = State.LastMarketContext;
        if (cycle.BreakEvenPrice is { } breakEven)
        {
            if (LevelStopLoss.Trail(levelSl, Direction, context, breakEven, close, Rules.TickSize) is { } trail && Dir * (trail.Price - current) > 0)
            {
                UpdateCycle(c => c with { TrailLevel = trail });
                SetStopLoss(trail.Price, $"nachgezogen unter {trail.Text}");
            }

            return;
        }

        var average = cycle.AveragePrice;
        if (levelSl.BreakEven is { Enabled: true } settings && LevelStopLoss.BreakEvenReached(settings, Direction, average, current, close))
        {
            var entryFees = cycle.PositionNotional > 0 ? cycle.Fees / cycle.PositionNotional : 0;
            var price = LevelStopLoss.BreakEvenPrice(settings, Direction, average, entryFees, Rules.TakerFeeRate, Rules.TickSize);
            // A break-even closer to the price than the minimum gap would stop out at once - wait for more distance.
            if (Dir * (close * (1 - Dir * settings.MinGapPct / 100) - price) >= 0)
            {
                SetBreakEven(levelSl, price, close);
                return;
            }
        }

        if (cycle.StopLossLevel != null
            && LevelStopLoss.Select(levelSl, Direction, context, cycle.Ladder.LastOrDefault()?.Price ?? cycle.AnchorPrice ?? average,
                cycle.MaxWeightedAveragePrice ?? average, null, Rules.TickSize) is { } moved
            && Dir * (moved.Price - current) > 0)
        {
            UpdateCycle(c => c with { StopLossLevel = moved });
            SetStopLoss(moved.Price, $"unter {moved.Text}");
        }
    }

    private void SetBreakEven(LevelStopLossSettings levelSl, decimal breakEven, decimal close)
    {
        var trail = LevelStopLoss.Trail(levelSl, Direction, State.LastMarketContext, breakEven, close, Rules.TickSize);
        var stop = trail?.Price ?? breakEven;
        var dropped = DropOpenAveragingOrders();
        UpdateCycle(c => c with { BreakEvenPrice = breakEven, TrailLevel = trail });
        var rr = F(levelSl.BreakEven.TriggerRr);
        Journal(JournalLevel.Info, BotJournalEventType.BreakEvenSet,
            (trail != null ? $"SL unter {trail.Text} {F(stop)} (RR {rr}:1)." : $"SL auf Einstand {F(stop)} (RR {rr}:1, kein Level dazwischen).")
            + (dropped.Count > 0 ? $" MO {string.Join(", ", dropped)} entfallen." : string.Empty),
            ("breakEven", breakEven), ("stopLoss", stop), ("price", close), ("levels", string.Join(",", dropped)));
        if (Dir * (stop - Cycle!.StopLossPrice!.Value) > 0)
        {
            SetStopLoss(stop, trail != null ? $"unter {trail.Text}" : "Einstand");
        }
    }

    /// <summary>Cancels the averaging orders not filled yet and skips their levels for good; the indices dropped.</summary>
    private List<int> DropOpenAveragingOrders()
    {
        var dropped = Cycle!.Ladder.Where(l => l.Status is LadderLevelStatus.Pending or LadderLevelStatus.Placed).Select(l => l.Index).ToList();
        foreach (var index in dropped)
        {
            foreach (var order in Cycle!.Orders.Where(o => o.Ref.Role == OrderRole.Averaging && o.Ref.Index == index && o.IsWorking).ToList())
            {
                RequestCancel(order.Ref);
            }

            SetLevelStatus(index, LadderLevelStatus.Skipped);
        }

        return dropped;
    }

    /// <summary>Rule 4: only a REGULAR stop loss relative to the current average moves with averaging fills (the
    /// max.-weighted-average one is fixed, a trailing one never moves backwards).</summary>
    private void RefreshStopLossAfterAveraging()
    {
        var sl = Config.StopLoss;
        if (sl.Enabled && sl.Mode == StopLossMode.Regular && sl.Reference == StopLossReference.AveragePrice && !StopLossAtLevel)
        {
            SetStopLoss(RegularStopLossPrice());
        }
    }

    private void RefreshStopLossForConfigChange()
    {
        // DCA-17: during a ride the stop is the floor above the average - a changed stop loss must not pull it back.
        // DCA-22: a stop at a level or the break-even isn't the percentage's either.
        if (Cycle!.TakeProfitPhase == TakeProfitPhase.Riding || StopLossAtLevel)
        {
            return;
        }

        var sl = Config.StopLoss;
        if (!sl.Enabled)
        {
            if (Cycle!.StopLossPrice != null)
            {
                ClearPositionStop(PositionStopKind.StopLoss);
            }

            return;
        }

        var price = RegularStopLossPrice();
        if (sl.Mode == StopLossMode.Trailing && Cycle!.TrailingStopExtreme is { } extreme)
        {
            var trailing = DcaPriceRules.StopLossPrice(Direction, extreme, sl.Pct, Rules.TickSize);
            price = Dir > 0 ? Math.Max(price, trailing) : Math.Min(price, trailing);
        }

        SetStopLoss(price);
        CancelLevelsBeyondStopLoss();
    }

    /// <summary>§5.4: on every new favorable extreme E the trailing stop moves to E · (1 − dir · sl/100) - never back.</summary>
    private void UpdateTrailingStopLoss(decimal price)
    {
        var sl = Config.StopLoss;
        var cycle = Cycle!;
        if (!sl.Enabled || sl.Mode != StopLossMode.Trailing || cycle.TrailingStopExtreme is not { } extreme || Dir * (price - extreme) <= 0)
        {
            return;
        }

        UpdateCycle(c => c with { TrailingStopExtreme = price });
        var candidate = DcaPriceRules.StopLossPrice(Direction, price, sl.Pct, Rules.TickSize);
        if (cycle.StopLossPrice is { } current && Dir * (candidate - current) <= 0)
        {
            return;
        }

        SetStopLoss(candidate);
        CancelLevelsBeyondStopLoss();
    }

    // ===================================================================================== rule 7: targets

    /// <summary>Profit target / max loss on the TOTAL result (realized + current cycle incl. unrealized).</summary>
    /// <returns>True when a target was reached and the bot is stopping.</returns>
    private bool CheckTargets()
    {
        var risk = Config.Risk;
        if (State.Status is not (BotStatus.Running or BotStatus.Paused) || (risk.TotalProfitTarget == null && risk.MaxTotalLoss == null)
            || Cycle?.Phase == CyclePhase.Closing)
        {
            return false;
        }

        var total = TotalPnl();
        if (risk.TotalProfitTarget is { } target && total >= Threshold(target))
        {
            Journal(JournalLevel.Info, BotJournalEventType.TargetReached, $"Ziel Gesamtgewinn erreicht ({F(total)} USDT).",
                ("total", total), ("target", Threshold(target)));
            EndCycleAndStop(CloseReason.ProfitTarget, BotStopReason.ProfitTarget, "Ziel Gesamtgewinn erreicht – Bot wird gestoppt");
            return true;
        }

        if (risk.MaxTotalLoss is { } maxLoss && total <= -Threshold(maxLoss))
        {
            Journal(JournalLevel.Warning, BotJournalEventType.TargetReached, $"Erlaubter max. Verlust erreicht ({F(total)} USDT).",
                ("total", total), ("limit", -Threshold(maxLoss)));
            EndCycleAndStop(CloseReason.MaxLoss, BotStopReason.MaxLoss, "Max. Verlust erreicht – Bot wird gestoppt");
            return true;
        }

        return false;
    }

    private decimal TotalPnl()
    {
        var total = State.Totals.RealizedPnl;
        if (Cycle is { } cycle)
        {
            var unrealized = cycle.PositionQuantity > 0 && State.LastPrice is { } price ? Dir * cycle.PositionQuantity * (price - cycle.AveragePrice) : 0;
            total += cycle.RealizedGross - cycle.Fees + cycle.Funding + unrealized;
        }

        return total;
    }

    private decimal Threshold(ThresholdSetting setting)
        => setting.Unit == ThresholdUnit.PercentOfMargin ? setting.Value / 100 * Config.InitialMargin : setting.Value;

    // ===================================================================================== closing

    /// <summary>Close the position (if any) at market and stop the bot afterwards; without a position stop right away.</summary>
    private void EndCycleAndStop(CloseReason reason, BotStopReason stopReason, string message)
    {
        if (Cycle is { PositionQuantity: > 0 })
        {
            IssueClose(reason, stopReason);
            if (State.Status != BotStatus.Stopping)
            {
                SetStatus(BotStatus.Stopping, null, message, BotJournalEventType.BotStopping);
            }

            return;
        }

        if (Cycle != null)
        {
            UpdateCycle(c => c with { StopAfterClose = stopReason });
            CloseCycle(reason);
            return;
        }

        SetStatus(BotStatus.Stopped, stopReason, message, BotJournalEventType.BotStopped);
    }

    /// <summary>Cancel all working orders and close the whole position with a reduce-only market order.</summary>
    private void IssueClose(CloseReason reason, BotStopReason? stopAfter)
    {
        var cycle = Cycle!;
        foreach (var order in cycle.Orders.Where(o => o.IsWorking))
        {
            RequestCancel(order.Ref);
        }

        if (cycle.PositionTakeProfitStop != null)
        {
            ClearPositionStop(PositionStopKind.TakeProfit);
        }

        var quantity = Cycle!.PositionQuantity;
        var orderRef = NextRef(OrderRole.Close, 0);
        AddOrder(new BotOrderState(orderRef, ExitSide, OrderKind.Market, null, quantity, ReduceOnly: true));
        Emit(new ClosePosition(orderRef, ExitSide, quantity, reason));
        UpdateCycle(c => c with
        {
            Phase = CyclePhase.Closing,
            PendingCloseReason = reason,
            StopAfterClose = stopAfter ?? c.StopAfterClose,
            CloseRetryPending = false
        });
        Journal(JournalLevel.Info, BotJournalEventType.CloseRequested, $"Position wird geschlossen ({reason}).",
            ("reason", reason), ("quantity", quantity));
    }

    /// <summary>The position is gone: clean up, record the result, then decide what comes next (rules 5/6/8/9).</summary>
    /// <param name="exitPrice">The price of the closing fill - where a reentry wait (DCA-18) counts from.</param>
    private void CloseCycle(CloseReason reason, decimal? exitPrice = null)
    {
        var cycle = Cycle!;
        foreach (var order in cycle.Orders.Where(o => o.IsWorking))
        {
            RequestCancel(order.Ref);
        }

        var stopLossConsumed = reason is CloseReason.StopLoss or CloseReason.TrailingStopLoss or CloseReason.Liquidation
                               || (reason == CloseReason.ImpulseTrailing && cycle.RideExit == ImpulseExit.Floor);
        var takeProfitStopConsumed = reason is CloseReason.TakeProfit or CloseReason.Liquidation;
        if (cycle.StopLossPrice != null && !stopLossConsumed)
        {
            ClearPositionStop(PositionStopKind.StopLoss);
        }

        if (Cycle!.PositionTakeProfitStop != null && !takeProfitStopConsumed)
        {
            ClearPositionStop(PositionStopKind.TakeProfit);
        }

        var stopAfter = cycle.StopAfterClose;
        FinishCycle(reason, positionLeftOpen: false);

        if (stopAfter is { } stopReason)
        {
            SetStatus(BotStatus.Stopped, stopReason, StopMessage(stopReason), BotJournalEventType.BotStopped);
            return;
        }

        switch (reason)
        {
            case CloseReason.Liquidation:
                SetStatus(BotStatus.Stopped, BotStopReason.Liquidation, "Position liquidiert – Bot gestoppt", BotJournalEventType.BotStopped,
                    JournalLevel.Error);
                return;
            case CloseReason.StopLoss or CloseReason.TrailingStopLoss when Config.StopLoss.AfterHit == AfterStopLossAction.StopBot:
                SetStatus(BotStatus.Stopped, BotStopReason.StopLoss, "Stop Loss ausgelöst – Bot gestoppt", BotJournalEventType.BotStopped,
                    JournalLevel.Warning);
                return;
            case CloseReason.External when State.Status == BotStatus.Running:
                SetStatus(BotStatus.Paused, null, "Position außerhalb des Bots geschlossen – Bot pausiert", BotJournalEventType.BotPaused,
                    JournalLevel.Warning);
                return;
        }

        if (CheckTargets())
        {
            return;
        }

        if (reason is CloseReason.TakeProfit or CloseReason.TrailingTakeProfit or CloseReason.ImpulseTrailing
            && ReentryConfig is { } reentry && (exitPrice ?? State.LastPrice) is { } exit)
        {
            StartReentryWatch(reentry, exit);
        }

        TryStartCycle();
    }

    /// <summary>Records the cycle result (summary command + totals) and removes the cycle. A cycle that never got a
    /// fill leaves no summary.</summary>
    private void FinishCycle(CloseReason reason, bool positionLeftOpen)
    {
        var cycle = Cycle!;
        if (cycle.MaxPositionQuantity > 0)
        {
            var net = cycle.RealizedGross - cycle.Fees + cycle.Funding;
            var summary = new CycleSummary(
                cycle.Number,
                cycle.StartedAt,
                _now,
                reason,
                cycle.AnchorPrice ?? 0,
                cycle.EntryQuantity > 0 ? cycle.EntryNotional / cycle.EntryQuantity : 0,
                cycle.MaxPositionQuantity,
                cycle.AveragingOrdersFilled,
                cycle.RealizedGross,
                cycle.Fees,
                cycle.Funding,
                net,
                positionLeftOpen)
            {
                AveragingHeldBack = cycle.Ladder.Count(l => l.HeldBack),
                AveragingMissed = cycle.Ladder.Count(l => l.ReachedWhileHeldBack && l.Status != LadderLevelStatus.Filled),
                ImpulseExit = cycle.Ride != null ? cycle.RideExit : null,
                ImpulseExtraPnl = cycle is { Ride: { } ride, RideExit: not null } ? net - RegularTakeProfitNet(cycle, ride) : null,
                TakeProfitLevel = cycle.TakeProfitLevel?.Family,
                StartRr = cycle.StartLevel?.Rr,
                StopLossLevel = cycle.StopLossLevel?.Family,
                BreakEven = cycle.BreakEvenPrice != null,
                LadderCoveragePct = cycle.LadderCoveragePct,
                RetestLevel = cycle.RetestLevel
            };
            Emit(new CycleClosed(summary));
            Journal(net >= 0 ? JournalLevel.Info : JournalLevel.Warning, BotJournalEventType.CycleClosed,
                $"Zyklus {cycle.Number} beendet ({reason}): {F(net)} USDT netto.",
                ("cycle", cycle.Number), ("reason", reason), ("net", net), ("fees", cycle.Fees), ("averagingOrdersFilled", cycle.AveragingOrdersFilled));

            var totals = State.Totals;
            State = State with
            {
                Totals = totals with
                {
                    CyclesClosed = totals.CyclesClosed + 1,
                    CyclesWon = totals.CyclesWon + (net > 0 ? 1 : 0),
                    RealizedPnl = totals.RealizedPnl + net,
                    Fees = totals.Fees + cycle.Fees,
                    Funding = totals.Funding + cycle.Funding
                }
            };
        }

        State = State with { Cycle = null, NextCycleAllowedAt = _now.AddSeconds(Config.CycleCooldownSeconds) };
    }

    // ===================================================================================== status

    private void SetStatus(BotStatus status, BotStopReason? reason, string message, BotJournalEventType eventType, JournalLevel level = JournalLevel.Info)
    {
        State = State with { Status = status, StopReason = reason, StatusMessage = message };
        Emit(new StatusChanged(status, reason, message));
        Journal(level, eventType, message, ("status", status), ("reason", reason));
    }

    /// <summary>No new entries any more; an open position keeps its take profit and stop loss.</summary>
    private void SetError(string message)
    {
        if (Cycle is { } cycle)
        {
            foreach (var order in cycle.Orders.Where(o => o.IsWorking && o.Ref.IsEntry))
            {
                RequestCancel(order.Ref);
            }

            if (Cycle!.PositionQuantity <= 0 && Cycle.MaxPositionQuantity <= 0)
            {
                State = State with { Cycle = null };
            }
        }

        SetStatus(BotStatus.Error, BotStopReason.Error, message, BotJournalEventType.BotError, JournalLevel.Error);
    }

    // ===================================================================================== helpers

    private DcaBotConfig ScaledConfig(decimal scale)
        => scale == 1m
            ? Config
            : Config with
            {
                BaseOrder = Config.BaseOrder with { Margin = Config.BaseOrder.Margin * scale },
                Averaging = Config.Averaging with { Margin = Config.Averaging.Margin * scale }
            };

    private static decimal BaseFilledQuantity(DcaCycleState cycle)
        => cycle.Orders.Where(o => o.Ref.Role == OrderRole.Base).Sum(o => o.FilledQuantity);

    private OrderRef NextRef(OrderRole role, int index)
    {
        var cycle = Cycle!;
        var revision = cycle.Orders.Where(o => o.Ref.Role == role && o.Ref.Index == index).Select(o => o.Ref.Revision).DefaultIfEmpty(-1).Max() + 1;
        return new OrderRef(cycle.Number, role, index, revision);
    }

    private void Place(OrderRef orderRef, OrderSide side, OrderKind kind, decimal? price, decimal quantity, bool reduceOnly)
    {
        AddOrder(new BotOrderState(orderRef, side, kind, price, quantity, reduceOnly));
        Emit(new PlaceOrder(orderRef, side, kind, price, quantity, reduceOnly));
    }

    private void AddOrder(BotOrderState order) => UpdateCycle(c => c with { Orders = c.Orders.Add(order) });

    private void RequestCancel(OrderRef orderRef)
    {
        if (FindOrder(orderRef) is not { IsWorking: true } order)
        {
            return;
        }

        SetOrder(order with { Status = BotOrderStatus.CancelRequested });
        Emit(new CancelOrder(orderRef));
    }

    private void ClearPositionStop(PositionStopKind kind)
    {
        Emit(new ClearPositionStop(kind));
        UpdateCycle(c => kind == PositionStopKind.StopLoss ? c with { StopLossPrice = null } : c with { PositionTakeProfitStop = null });
    }

    private BotOrderState? FindOrder(OrderRef orderRef) => Cycle?.Orders.FirstOrDefault(o => o.Ref == orderRef);

    private void SetOrder(BotOrderState order)
        => UpdateCycle(c => c with { Orders = c.Orders.SetItem(c.Orders.FindIndex(o => o.Ref == order.Ref), order) });

    private void SetLevelStatus(int index, LadderLevelStatus status)
        => UpdateCycle(c =>
        {
            var position = c.Ladder.FindIndex(l => l.Index == index);
            return position < 0 ? c : c with { Ladder = c.Ladder.SetItem(position, c.Ladder[position] with { Status = status }) };
        });

    private void UpdateCycle(Func<DcaCycleState, DcaCycleState> update)
    {
        if (State.Cycle is { } cycle)
        {
            State = State with { Cycle = update(cycle) };
        }
    }

    private void UnexpectedOrderEvent(OrderRef orderRef, string what)
        => Journal(JournalLevel.Warning, BotJournalEventType.UnexpectedEvent, $"{what} für unbekannte Order {orderRef} ignoriert.", ("order", orderRef));

    private void Emit(BotCommand command) => Commands.Add(command);

    private void Journal(JournalLevel level, BotJournalEventType eventType, string message, params (string Key, object? Value)[] data)
        => Commands.Add(new Journal(level, eventType, DecisionTrace.Of(message, data)));

    private static string PositionChangeMessage(ExternalChangeReason reason) => reason switch
    {
        ExternalChangeReason.StopLoss => "Stop Loss an der Börse ausgelöst.",
        ExternalChangeReason.TakeProfit => "Take Profit an der Börse ausgelöst.",
        ExternalChangeReason.Liquidation => "Position wurde liquidiert.",
        ExternalChangeReason.Manual => "Position wurde manuell verändert.",
        _ => "Position hat sich unerwartet verändert."
    };

    private static string StopMessage(BotStopReason reason) => reason switch
    {
        BotStopReason.ProfitTarget => "Ziel Gesamtgewinn erreicht – Bot gestoppt",
        BotStopReason.MaxLoss => "Max. Verlust erreicht – Bot gestoppt",
        BotStopReason.StopLoss => "Stop Loss ausgelöst – Bot gestoppt",
        BotStopReason.Liquidation => "Position liquidiert – Bot gestoppt",
        BotStopReason.Error => "Bot wegen eines Fehlers gestoppt",
        _ => "Bot gestoppt"
    };

    private static string F(decimal value) => DecimalText.Format(value);
}
