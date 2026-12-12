namespace CryptoManager.Net.Charts.OrderPanel;

/// <summary>
/// Pure, UI-free risk/order math - see doc/Feature Orderpanel/README.md's "Rechenkern (verbindlich)" section
/// for the authoritative formulas this implements verbatim. No rounding happens internally (only at display
/// time via the Pips helper and whatever formatting the UI applies) so chained calculations never accumulate
/// rounding error.
/// </summary>
public static class OrderCalculator
{
    public static OrderEvaluation Evaluate(OrderDraft draft, RuleSet rules, Instrument instrument, Account account)
    {
        var buy = draft.Side == OrderSide.Buy;
        var entry = draft.OrderType == OrderPanelOrderType.Market
            ? (buy ? instrument.Ask : instrument.Bid)
            : draft.Price ?? (buy ? instrument.Ask : instrument.Bid);

        var riskAmount = account.Balance * rules.RiskPct / 100.0;

        double units;
        double slDist;
        double slPrice;
        if (rules.SizeMode == SizeMode.Size)
        {
            slPrice = draft.SlPrice;
            slDist = buy ? entry - slPrice : slPrice - entry;
            units = slDist > 0 ? riskAmount / slDist : 0;
        }
        else
        {
            units = draft.Lots * instrument.LotSize;
            slDist = units > 0 ? riskAmount / units : 0;
            slPrice = buy ? entry - slDist : entry + slDist;
        }

        var lots = instrument.LotSize > 0 ? units / instrument.LotSize : 0;
        var notional = units * entry;
        var leverage = Math.Max(1, draft.Leverage);
        var margin = leverage > 0 ? notional / leverage : notional;

        var tpDist = buy ? draft.TpPrice - entry : entry - draft.TpPrice;
        var rr = slDist > 0 ? tpDist / slDist : 0;
        var profitPct = entry != 0 ? tpDist / entry * 100.0 : 0;
        var gain = tpDist * units;
        var lossAmount = slDist * units;
        var gainPctOfAccount = account.Balance != 0 ? gain / account.Balance * 100.0 : 0;
        var lossPctOfAccount = account.Balance != 0 ? lossAmount / account.Balance * 100.0 : 0;

        var requiredTp = rules.MinTarget.Mode == TargetMode.RiskReward
            ? (buy ? entry + slDist * rules.MinTarget.Rr : entry - slDist * rules.MinTarget.Rr)
            : entry * (1 + (buy ? 1 : -1) * rules.MinTarget.Pct / 100.0);

        var checks = BuildChecks(draft, rules, instrument, buy, entry, slDist, rr, profitPct, leverage, margin, account, requiredTp);
        var blockReasons = checks.Where(c => !c.Ok).Select(c => c.Detail).ToArray();

        return new OrderEvaluation(
            Entry: entry,
            RiskAmount: riskAmount,
            SlPrice: slPrice,
            SlDist: slDist,
            SlPips: Pips(slDist, instrument.Pip),
            Units: units,
            Lots: lots,
            Notional: notional,
            Leverage: leverage,
            Margin: margin,
            TpDist: tpDist,
            TpPips: Pips(tpDist, instrument.Pip),
            Rr: rr,
            ProfitPct: profitPct,
            Gain: gain,
            GainPctOfAccount: gainPctOfAccount,
            LossAmount: lossAmount,
            LossPctOfAccount: lossPctOfAccount,
            RequiredTp: requiredTp,
            Checks: checks,
            Blocked: blockReasons.Length > 0,
            BlockReasons: blockReasons);
    }

    private static List<OrderCheck> BuildChecks(
        OrderDraft draft, RuleSet rules, Instrument instrument, bool buy, double entry, double slDist,
        double rr, double profitPct, double leverage, double margin, Account account, double requiredTp)
    {
        var checks = new List<OrderCheck>();

        var hasValidSl = slDist > 0;
        var slOk = !rules.RequireSl || hasValidSl;
        checks.Add(new OrderCheck(
            "require-sl",
            slOk,
            "Stop Loss gesetzt",
            hasValidSl
                ? $"SL {Pips(slDist, instrument.Pip)} Pips entfernt"
                : $"Setze einen Stop Loss {(buy ? "unter" : "über")} dem Einstieg.",
            slOk
                ? null
                : d => d.SlPrice = buy ? entry * 0.99 : entry * 1.01));

        // >= per README.md ("Mindestziel erreicht" passes AT the minimum, not just above it) - a tiny
        // epsilon absorbs floating-point rounding noise from the SL/TP-percentage chain (e.g. a 0.4% SL /
        // 0.8% TP pair meant to be exactly RR 2:1 can compute as 1.9999999999999998), which otherwise showed
        // red right at a value the user set up specifically to be exactly on the boundary.
        const double TargetToleranceEpsilon = 1e-9;
        var targetOk = rules.MinTarget.Mode == TargetMode.RiskReward
            ? rr >= rules.MinTarget.Rr - TargetToleranceEpsilon
            : profitPct >= rules.MinTarget.Pct - TargetToleranceEpsilon;
        var targetDetail = rules.MinTarget.Mode == TargetMode.RiskReward
            ? $"CRV {rr:0.0}:1 (Minimum {rules.MinTarget.Rr:0.0}:1)"
            : $"{profitPct:0.00}% Ziel (Minimum {rules.MinTarget.Pct:0.00}%)";
        checks.Add(new OrderCheck(
            "min-target",
            targetOk,
            "Mindestziel erreicht",
            targetDetail,
            targetOk ? null : d => d.TpPrice = requiredTp));

        var leverageOk = leverage <= rules.MaxLeverage;
        checks.Add(new OrderCheck(
            "max-leverage",
            leverageOk,
            "Hebel innerhalb Limit",
            $"{leverage:0.#}× (max {rules.MaxLeverage:0.#}×)",
            leverageOk ? null : d => d.Leverage = rules.MaxLeverage));

        var marginOk = margin <= account.Balance;
        checks.Add(new OrderCheck(
            "margin-within-balance",
            marginOk,
            "Kosten innerhalb Guthaben",
            marginOk
                ? $"Kosten {margin:0.00} von {account.Balance:0.00}"
                // No single unambiguous fix - README.md explicitly leaves this to the user ("weniger Lots
                // oder höherer Hebel"), so unlike the other three checks this one has no Fix delegate.
                : "Kosten übersteigen dein Guthaben — weniger Lots oder höherer Hebel."));

        return checks;
    }

    /// <summary>Distance in price units to a whole number of pips, always non-negative - matches README.md's
    /// display convention ("Pips ganzzahlig").</summary>
    public static int Pips(double priceDistance, double pip) =>
        pip > 0 ? (int)Math.Round(Math.Abs(priceDistance) / pip, MidpointRounding.AwayFromZero) : 0;

    /// <summary>Inverse of <see cref="Pips"/> - a signed price distance from a pip count and direction, for
    /// the SL/TP fields' USDT-⇄-Pips unit toggle.</summary>
    public static double PriceFromPips(double basePrice, double pips, double pip, bool above) =>
        above ? basePrice + pips * pip : basePrice - pips * pip;

    /// <summary>Position-size field's USDT-⇄-Lots unit toggle: "Eingabe im USDT-Modus des Grössenfelds" in
    /// README.md - the cost the user typed, converted to lots at the current entry/leverage.</summary>
    public static double LotsFromCost(double costUsdt, double leverage, double entry, double lotSize) =>
        lotSize > 0 && entry > 0 ? costUsdt * leverage / entry / lotSize : 0;

    public static double CostFromLots(double lots, double leverage, double entry, double lotSize) =>
        leverage > 0 ? lots * lotSize * entry / leverage : 0;
}
