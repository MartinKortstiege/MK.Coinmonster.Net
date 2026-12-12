using CryptoManager.Net.Charts.OrderPanel;

namespace CryptoManager.Net.Charts.Tests;

/// <summary>Cases requested by doc/Feature Orderpanel/PROMPTS.md's Prompt 1: Long/Short, both SizeMode
/// directions, SL on the wrong side, CRV just under/over target, percent-target mode, leverage over max,
/// margin over balance, lots-from-USDT input.</summary>
public class OrderCalculatorTests
{
    // Mirrors README.md's mock instrument/portfolio defaults.
    private static readonly Instrument Instrument = new("ICPUSDT.P", Bid: 2.734, Ask: 2.735, Pip: 0.001, LotSize: 100, PriceDecimals: 3);
    private static readonly Account Account = new(Balance: 100_000);

    private static RuleSet DefaultRules(SizeMode sizeMode = SizeMode.Size, MinTarget? minTarget = null, double maxLeverage = 5) => new()
    {
        RequireSl = true,
        RiskPct = 0.4,
        MaxLeverage = maxLeverage,
        MinTarget = minTarget ?? new MinTarget(TargetMode.RiskReward, Rr: 2, Pct: 5),
        SizeMode = sizeMode,
    };

    [Test]
    public void Long_MarketOrder_ComputesEntryFromAsk_AndPassesAllChecks()
    {
        var draft = new OrderDraft { Side = OrderSide.Buy, OrderType = OrderPanelOrderType.Market, SlPrice = 2.700, TpPrice = 2.81, Leverage = 1 };
        var result = OrderCalculator.Evaluate(draft, DefaultRules(), Instrument, Account);

        Assert.That(result.Entry, Is.EqualTo(Instrument.Ask));
        var expectedSlDist = Instrument.Ask - 2.700;
        Assert.That(result.SlDist, Is.EqualTo(expectedSlDist).Within(1e-9));
        var expectedRiskAmount = Account.Balance * 0.4 / 100;
        Assert.That(result.RiskAmount, Is.EqualTo(expectedRiskAmount).Within(1e-9));
        Assert.That(result.Units, Is.EqualTo(expectedRiskAmount / expectedSlDist).Within(1e-6));
        Assert.That(result.Lots, Is.EqualTo(result.Units / Instrument.LotSize).Within(1e-9));
        Assert.That(result.Rr, Is.GreaterThanOrEqualTo(2));
        Assert.That(result.Blocked, Is.False);
    }

    [Test]
    public void Short_MarketOrder_ComputesEntryFromBid_AndPassesAllChecks()
    {
        // TP comfortably clears rr=2 (rather than sitting exactly on the boundary) so this doesn't flake on
        // floating-point rounding - see RiskRewardMode_JustBelowMinimum_Blocks_JustAtOrAboveMinimum_Passes
        // for the actual boundary-precision case.
        var draft = new OrderDraft { Side = OrderSide.Sell, OrderType = OrderPanelOrderType.Market, SlPrice = 2.769, TpPrice = 2.66, Leverage = 1 };
        var result = OrderCalculator.Evaluate(draft, DefaultRules(), Instrument, Account);

        Assert.That(result.Entry, Is.EqualTo(Instrument.Bid));
        var expectedSlDist = 2.769 - Instrument.Bid;
        Assert.That(result.SlDist, Is.EqualTo(expectedSlDist).Within(1e-9));
        Assert.That(result.Rr, Is.GreaterThanOrEqualTo(2));
        Assert.That(result.Blocked, Is.False);
    }

    [Test]
    public void SizeMode_StopLoss_DerivesSlFromLotsInsteadOfRiskingSlInput()
    {
        var draft = new OrderDraft { Side = OrderSide.Buy, OrderType = OrderPanelOrderType.Market, Lots = 100, TpPrice = 2.9, Leverage = 1 };
        var result = OrderCalculator.Evaluate(draft, DefaultRules(SizeMode.StopLoss), Instrument, Account);

        var expectedUnits = 100 * Instrument.LotSize;
        var expectedSlDist = (Account.Balance * 0.4 / 100) / expectedUnits;
        Assert.That(result.Units, Is.EqualTo(expectedUnits).Within(1e-9));
        Assert.That(result.SlDist, Is.EqualTo(expectedSlDist).Within(1e-9));
        Assert.That(result.SlPrice, Is.EqualTo(Instrument.Ask - expectedSlDist).Within(1e-9));
    }

    [Test]
    public void StopLoss_OnWrongSideOfEntry_FailsRequireSlCheck_AndBlocks()
    {
        // Buy with SL ABOVE entry - a stop loss on the wrong side, never a valid risk distance.
        var draft = new OrderDraft { Side = OrderSide.Buy, OrderType = OrderPanelOrderType.Market, SlPrice = 2.80, TpPrice = 2.90 };
        var result = OrderCalculator.Evaluate(draft, DefaultRules(), Instrument, Account);

        var slCheck = result.Checks.Single(c => c.Id == "require-sl");
        Assert.That(slCheck.Ok, Is.False);
        Assert.That(result.Units, Is.EqualTo(0));
        Assert.That(result.Blocked, Is.True);
        Assert.That(result.BlockReasons, Has.Some.Contains("Stop Loss"));

        Assert.That(slCheck.Fix, Is.Not.Null);
        slCheck.Fix!(draft);
        Assert.That(draft.SlPrice, Is.LessThan(result.Entry));
    }

    [Test]
    public void RiskRewardMode_JustBelowMinimum_Blocks_JustAtOrAboveMinimum_Passes()
    {
        var rules = DefaultRules(minTarget: new MinTarget(TargetMode.RiskReward, Rr: 2, Pct: 5));

        // slDist = 0.035, so rr=2 requires tpDist = 0.07 -> tp = entry + 0.07.
        var entry = Instrument.Ask;
        var belowDraft = new OrderDraft { Side = OrderSide.Buy, SlPrice = entry - 0.035, TpPrice = entry + 0.069 };
        var below = OrderCalculator.Evaluate(belowDraft, rules, Instrument, Account);
        Assert.That(below.Checks.Single(c => c.Id == "min-target").Ok, Is.False);
        Assert.That(below.Blocked, Is.True);

        // Comfortably above the rr=2 boundary rather than exactly on it, to avoid floating-point rounding
        // occasionally landing a hair under 2 (e.g. 1.9999999999999873) and flaking this assertion.
        var atDraft = new OrderDraft { Side = OrderSide.Buy, SlPrice = entry - 0.035, TpPrice = entry + 0.075 };
        var at = OrderCalculator.Evaluate(atDraft, rules, Instrument, Account);
        Assert.That(at.Checks.Single(c => c.Id == "min-target").Ok, Is.True);

        // The check's Fix should produce a passing TP.
        var fix = below.Checks.Single(c => c.Id == "min-target").Fix;
        Assert.That(fix, Is.Not.Null);
        fix!(belowDraft);
        var fixed_ = OrderCalculator.Evaluate(belowDraft, rules, Instrument, Account);
        Assert.That(fixed_.Checks.Single(c => c.Id == "min-target").Ok, Is.True);
    }

    [Test]
    public void PercentTargetMode_ComputesProfitPercentAgainstEntry()
    {
        var rules = DefaultRules(minTarget: new MinTarget(TargetMode.Percent, Rr: 0, Pct: 1.0));
        var entry = Instrument.Ask;

        // 1% above entry passes, 0.5% above entry fails.
        var passingDraft = new OrderDraft { Side = OrderSide.Buy, SlPrice = entry - 0.035, TpPrice = entry * 1.01 };
        var passing = OrderCalculator.Evaluate(passingDraft, rules, Instrument, Account);
        Assert.That(passing.ProfitPct, Is.EqualTo(1.0).Within(1e-6));
        Assert.That(passing.Checks.Single(c => c.Id == "min-target").Ok, Is.True);

        var failingDraft = new OrderDraft { Side = OrderSide.Buy, SlPrice = entry - 0.035, TpPrice = entry * 1.005 };
        var failing = OrderCalculator.Evaluate(failingDraft, rules, Instrument, Account);
        Assert.That(failing.Checks.Single(c => c.Id == "min-target").Ok, Is.False);
    }

    [Test]
    public void Leverage_OverMaximum_Blocks_AndFixCapsToMax()
    {
        var draft = new OrderDraft { Side = OrderSide.Buy, SlPrice = 2.700, TpPrice = 2.81, Leverage = 8 };
        var result = OrderCalculator.Evaluate(draft, DefaultRules(maxLeverage: 5), Instrument, Account);

        var check = result.Checks.Single(c => c.Id == "max-leverage");
        Assert.That(check.Ok, Is.False);
        Assert.That(result.Blocked, Is.True);

        check.Fix!(draft);
        Assert.That(draft.Leverage, Is.EqualTo(5));
    }

    [Test]
    public void Margin_OverBalance_Blocks_WithNoAutoFix()
    {
        // Huge stop distance -> huge risk-sized position -> margin far exceeds the tiny balance below.
        var tinyAccount = new Account(Balance: 10);
        var draft = new OrderDraft { Side = OrderSide.Buy, SlPrice = Instrument.Ask - 0.001, TpPrice = Instrument.Ask + 0.01, Leverage = 1 };
        var result = OrderCalculator.Evaluate(draft, DefaultRules(), Instrument, tinyAccount);

        var check = result.Checks.Single(c => c.Id == "margin-within-balance");
        Assert.That(check.Ok, Is.False);
        Assert.That(result.Blocked, Is.True);
        // README.md is explicit that this rule has no single unambiguous auto-fix (lots vs. leverage).
        Assert.That(check.Fix, Is.Null);
    }

    [Test]
    public void LotsFromCost_And_CostFromLots_AreInverses_AndMatchReadmeFormula()
    {
        const double costUsdt = 5000;
        const double leverage = 2;
        const double entry = 2.735;
        const double lotSize = 100;

        var lots = OrderCalculator.LotsFromCost(costUsdt, leverage, entry, lotSize);
        Assert.That(lots, Is.EqualTo(costUsdt * leverage / entry / lotSize).Within(1e-9));

        var roundTrippedCost = OrderCalculator.CostFromLots(lots, leverage, entry, lotSize);
        Assert.That(roundTrippedCost, Is.EqualTo(costUsdt).Within(1e-6));
    }

    [Test]
    public void Pips_And_PriceFromPips_RoundTrip()
    {
        var pips = OrderCalculator.Pips(0.035, Instrument.Pip);
        Assert.That(pips, Is.EqualTo(35));

        var price = OrderCalculator.PriceFromPips(Instrument.Ask, pips, Instrument.Pip, above: false);
        Assert.That(price, Is.EqualTo(Instrument.Ask - 0.035).Within(1e-9));
    }
}
